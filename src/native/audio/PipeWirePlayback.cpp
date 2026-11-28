#include <pipewire/pipewire.h>
#include <spa/param/audio/format-utils.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <iostream>
#include <optional>
#include <span>
#include <string>
#include <vector>

namespace
{
struct WavData
{
    std::uint32_t sampleRate{};
    std::uint16_t channels{};
    std::vector<std::uint8_t> pcm;
};

std::uint16_t read16(std::span<const std::uint8_t> bytes, std::size_t offset)
{
    return static_cast<std::uint16_t>(bytes[offset]) |
           static_cast<std::uint16_t>(bytes[offset + 1] << 8U);
}

std::uint32_t read32(std::span<const std::uint8_t> bytes, std::size_t offset)
{
    std::uint32_t value{};
    for (std::size_t byte = 0; byte < 4; ++byte)
    {
        value |= static_cast<std::uint32_t>(bytes[offset + byte]) << (byte * 8U);
    }
    return value;
}

std::optional<WavData> parseWav(std::span<const std::uint8_t> bytes)
{
    if (bytes.size() < 12 || std::memcmp(bytes.data(), "RIFF", 4) != 0 ||
        std::memcmp(bytes.data() + 8, "WAVE", 4) != 0)
    {
        return std::nullopt;
    }

    std::uint16_t formatTag{};
    std::uint16_t channels{};
    std::uint16_t bitsPerSample{};
    std::uint32_t sampleRate{};
    std::span<const std::uint8_t> pcm;
    for (std::size_t offset = 12; offset + 8 <= bytes.size();)
    {
        const auto chunkSize = read32(bytes, offset + 4);
        const auto dataOffset = offset + 8;
        if (dataOffset + chunkSize > bytes.size())
        {
            return std::nullopt;
        }
        if (std::memcmp(bytes.data() + offset, "fmt ", 4) == 0 && chunkSize >= 16)
        {
            formatTag = read16(bytes, dataOffset);
            channels = read16(bytes, dataOffset + 2);
            sampleRate = read32(bytes, dataOffset + 4);
            bitsPerSample = read16(bytes, dataOffset + 14);
        }
        else if (std::memcmp(bytes.data() + offset, "data", 4) == 0)
        {
            pcm = bytes.subspan(dataOffset, chunkSize);
        }
        offset = dataOffset + chunkSize + (chunkSize & 1U);
    }

    if (formatTag != 1 || bitsPerSample != 16 || channels == 0 || channels > 2 ||
        sampleRate < 8'000 || sampleRate > 192'000 || pcm.empty())
    {
        return std::nullopt;
    }
    return WavData{sampleRate, channels, {pcm.begin(), pcm.end()}};
}

struct PlaybackState
{
    pw_main_loop* loop{};
    pw_stream* stream{};
    std::span<const std::uint8_t> pcm;
    std::size_t offset{};
    bool draining{};
};

void onProcess(void* userData)
{
    auto& state = *static_cast<PlaybackState*>(userData);
    auto* pipewireBuffer = pw_stream_dequeue_buffer(state.stream);
    if (pipewireBuffer == nullptr)
    {
        return;
    }

    auto* buffer = pipewireBuffer->buffer;
    if (buffer->n_datas > 0)
    {
        auto& data = buffer->datas[0];
        if (data.data != nullptr && data.chunk != nullptr)
        {
            const auto remaining = state.pcm.size() - state.offset;
            const auto size = std::min<std::size_t>(remaining, data.maxsize);
            if (size > 0)
            {
                std::memcpy(data.data, state.pcm.data() + state.offset, size);
                state.offset += size;
            }
            data.chunk->offset = 0;
            data.chunk->stride = 0;
            data.chunk->size = static_cast<std::uint32_t>(size);
        }
    }
    pw_stream_queue_buffer(state.stream, pipewireBuffer);

    if (state.offset == state.pcm.size() && !state.draining)
    {
        state.draining = true;
        pw_stream_flush(state.stream, true);
    }
}

void onDrained(void* userData)
{
    auto& state = *static_cast<PlaybackState*>(userData);
    pw_main_loop_quit(state.loop);
}

void onStateChanged(void* userData, pw_stream_state, pw_stream_state state, const char* error)
{
    auto& playback = *static_cast<PlaybackState*>(userData);
    if (state == PW_STREAM_STATE_ERROR)
    {
        std::cerr << "PipeWire playback error: " << (error == nullptr ? "unknown" : error) << '\n';
        pw_main_loop_quit(playback.loop);
    }
}

constexpr pw_stream_events StreamEvents{
    .version = PW_VERSION_STREAM_EVENTS,
    .destroy = nullptr,
    .state_changed = onStateChanged,
    .control_info = nullptr,
    .io_changed = nullptr,
    .param_changed = nullptr,
    .add_buffer = nullptr,
    .remove_buffer = nullptr,
    .process = onProcess,
    .drained = onDrained,
    .command = nullptr,
    .trigger_done = nullptr,
};

int selfTest()
{
    std::array<std::uint8_t, 48> wav{};
    std::memcpy(wav.data(), "RIFF", 4);
    wav[4] = 40;
    std::memcpy(wav.data() + 8, "WAVEfmt ", 8);
    wav[16] = 16;
    wav[20] = 1;
    wav[22] = 1;
    wav[24] = 0x80;
    wav[25] = 0x3e;
    wav[28] = 0x00;
    wav[29] = 0x7d;
    wav[32] = 2;
    wav[34] = 16;
    std::memcpy(wav.data() + 36, "data", 4);
    wav[40] = 4;
    const auto parsed = parseWav(wav);
    if (!parsed || parsed->sampleRate != 16'000 || parsed->channels != 1 || parsed->pcm.size() != 4)
    {
        std::cerr << "WAV playback parser self-test failed.\n";
        return 1;
    }
    std::cout << "PipeWire playback WAV self-test passed.\n";
    return 0;
}
} // namespace

int main(int argc, char* argv[])
{
    if (argc == 2 && std::string(argv[1]) == "--self-test")
    {
        return selfTest();
    }
    if (argc != 3 || std::string(argv[1]) != "--input")
    {
        std::cerr << "Usage: ella-audio-playback --input FILE.wav\n";
        return 2;
    }

    std::ifstream input(argv[2], std::ios::binary);
    const std::vector<std::uint8_t> bytes((std::istreambuf_iterator<char>(input)),
                                          std::istreambuf_iterator<char>());
    const auto wav = parseWav(bytes);
    if (!wav)
    {
        std::cerr << "Ella playback accepts PCM 16-bit mono/stereo WAV files.\n";
        return 2;
    }

    pw_init(&argc, &argv);
    PlaybackState state;
    state.pcm = wav->pcm;
    state.loop = pw_main_loop_new(nullptr);
    if (state.loop == nullptr)
    {
        pw_deinit();
        return 1;
    }
    state.stream = pw_stream_new_simple(
        pw_main_loop_get_loop(state.loop), "Ella voice playback",
        pw_properties_new(PW_KEY_MEDIA_TYPE, "Audio", PW_KEY_MEDIA_CATEGORY, "Playback",
                          PW_KEY_MEDIA_ROLE, "Communication", nullptr),
        &StreamEvents, &state);
    if (state.stream == nullptr)
    {
        pw_main_loop_destroy(state.loop);
        pw_deinit();
        return 1;
    }

    std::array<std::uint8_t, 1024> podBuffer{};
    spa_pod_builder builder = SPA_POD_BUILDER_INIT(podBuffer.data(), podBuffer.size());
    spa_audio_info_raw format =
        SPA_AUDIO_INFO_RAW_INIT(.format = SPA_AUDIO_FORMAT_S16_LE, .rate = wav->sampleRate,
                                .channels = wav->channels);
    const spa_pod* parameters[] = {
        spa_format_audio_raw_build(&builder, SPA_PARAM_EnumFormat, &format)};
    const auto flags = static_cast<pw_stream_flags>(
        PW_STREAM_FLAG_AUTOCONNECT | PW_STREAM_FLAG_MAP_BUFFERS | PW_STREAM_FLAG_RT_PROCESS);
    const auto result =
        pw_stream_connect(state.stream, PW_DIRECTION_OUTPUT, PW_ID_ANY, flags, parameters, 1);
    if (result >= 0)
    {
        pw_main_loop_run(state.loop);
    }

    pw_stream_destroy(state.stream);
    pw_main_loop_destroy(state.loop);
    pw_deinit();
    return result < 0 ? 1 : 0;
}
