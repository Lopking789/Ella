#include <pipewire/pipewire.h>
#include <spa/param/audio/format-utils.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <csignal>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iostream>
#include <optional>
#include <string>
#include <thread>

namespace
{
constexpr std::uint32_t SampleRate = 16'000;
constexpr std::uint16_t Channels = 1;
constexpr std::uint16_t BitsPerSample = 16;
constexpr std::size_t WavHeaderSize = 44;

struct CaptureState
{
    pw_main_loop* loop{};
    pw_stream* stream{};
    std::FILE* output{};
    std::uint32_t pcmBytes{};
    std::uint64_t silenceSamples{};
    bool vad{};
    bool heardSpeech{};
};

std::array<std::uint8_t, WavHeaderSize> makeWavHeader(std::uint32_t pcmBytes)
{
    std::array<std::uint8_t, WavHeaderSize> header{};
    const auto writeText = [&header](std::size_t offset, const char* text, std::size_t length)
    { std::memcpy(header.data() + offset, text, length); };
    const auto write16 = [&header](std::size_t offset, std::uint16_t value)
    {
        header[offset] = static_cast<std::uint8_t>(value & 0xffU);
        header[offset + 1] = static_cast<std::uint8_t>((value >> 8U) & 0xffU);
    };
    const auto write32 = [&header](std::size_t offset, std::uint32_t value)
    {
        for (std::size_t byte = 0; byte < 4; ++byte)
        {
            header[offset + byte] = static_cast<std::uint8_t>((value >> (byte * 8U)) & 0xffU);
        }
    };

    constexpr auto byteRate = SampleRate * Channels * (BitsPerSample / 8U);
    constexpr auto blockAlign = Channels * (BitsPerSample / 8U);
    writeText(0, "RIFF", 4);
    write32(4, pcmBytes + 36U);
    writeText(8, "WAVE", 4);
    writeText(12, "fmt ", 4);
    write32(16, 16);
    write16(20, 1);
    write16(22, Channels);
    write32(24, SampleRate);
    write32(28, byteRate);
    write16(32, blockAlign);
    write16(34, BitsPerSample);
    writeText(36, "data", 4);
    write32(40, pcmBytes);
    return header;
}

void onProcess(void* userData)
{
    auto& state = *static_cast<CaptureState*>(userData);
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
            const auto available =
                data.maxsize > data.chunk->offset ? data.maxsize - data.chunk->offset : 0U;
            const auto size = std::min(data.chunk->size, available);
            const auto* samples = static_cast<const std::uint8_t*>(data.data) + data.chunk->offset;
            const auto written = std::fwrite(samples, 1, size, state.output);
            state.pcmBytes += static_cast<std::uint32_t>(written);
            if (state.vad && size >= sizeof(std::int16_t))
            {
                const auto* pcm = reinterpret_cast<const std::int16_t*>(samples);
                const auto sampleCount = size / sizeof(std::int16_t);
                std::uint64_t amplitude{};
                for (std::size_t index = 0; index < sampleCount; ++index)
                {
                    amplitude += static_cast<std::uint64_t>(std::abs(static_cast<int>(pcm[index])));
                }
                constexpr std::uint64_t speechThreshold = 600;
                const auto average = sampleCount == 0 ? 0 : amplitude / sampleCount;
                if (average >= speechThreshold)
                {
                    state.heardSpeech = true;
                    state.silenceSamples = 0;
                }
                else if (state.heardSpeech)
                {
                    state.silenceSamples += sampleCount / Channels;
                    constexpr auto silenceLimit = SampleRate * 9U / 10U;
                    if (state.silenceSamples >= silenceLimit)
                    {
                        pw_main_loop_quit(state.loop);
                    }
                }
            }
        }
    }
    pw_stream_queue_buffer(state.stream, pipewireBuffer);
}

void onStateChanged(void* userData, pw_stream_state, pw_stream_state state, const char* error)
{
    auto& capture = *static_cast<CaptureState*>(userData);
    if (state == PW_STREAM_STATE_ERROR)
    {
        std::cerr << "PipeWire stream error: " << (error == nullptr ? "unknown" : error) << '\n';
        pw_main_loop_quit(capture.loop);
    }
}

void onSignal(void* userData, int)
{
    auto& capture = *static_cast<CaptureState*>(userData);
    pw_main_loop_quit(capture.loop);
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
    .drained = nullptr,
    .command = nullptr,
    .trigger_done = nullptr,
};

struct Options
{
    std::string outputPath;
    int durationMs{};
    bool selfTest{};
    bool vad{};
};

std::optional<Options> parseOptions(int argc, char* argv[])
{
    Options options;
    for (int index = 1; index < argc; ++index)
    {
        const std::string argument = argv[index];
        if (argument == "--self-test")
        {
            options.selfTest = true;
        }
        else if (argument == "--vad")
        {
            options.vad = true;
        }
        else if (argument == "--output" && index + 1 < argc)
        {
            options.outputPath = argv[++index];
        }
        else if (argument == "--duration-ms" && index + 1 < argc)
        {
            options.durationMs = std::stoi(argv[++index]);
        }
        else
        {
            return std::nullopt;
        }
    }
    return options;
}

int selfTest()
{
    constexpr std::uint32_t pcmBytes = 32'000;
    const auto header = makeWavHeader(pcmBytes);
    const auto read32 = [&header](std::size_t offset)
    {
        std::uint32_t value{};
        for (std::size_t byte = 0; byte < 4; ++byte)
        {
            value |= static_cast<std::uint32_t>(header[offset + byte]) << (byte * 8U);
        }
        return value;
    };
    if (std::memcmp(header.data(), "RIFF", 4) != 0 ||
        std::memcmp(header.data() + 8, "WAVE", 4) != 0 || read32(40) != pcmBytes ||
        read32(24) != SampleRate)
    {
        std::cerr << "WAV header self-test failed.\n";
        return 1;
    }
    std::cout << "PipeWire capture WAV self-test passed.\n";
    return 0;
}
} // namespace

int main(int argc, char* argv[])
{
    const auto options = parseOptions(argc, argv);
    if (!options)
    {
        std::cerr << "Usage: ella-audio-capture --output FILE.wav [--duration-ms N] [--vad]\n";
        return 2;
    }
    if (options->selfTest)
    {
        return selfTest();
    }
    if (options->outputPath.empty())
    {
        std::cerr << "--output is required.\n";
        return 2;
    }

    pw_init(&argc, &argv);
    CaptureState state;
    state.vad = options->vad;
    state.output = std::fopen(options->outputPath.c_str(), "wb+");
    if (state.output == nullptr)
    {
        std::perror("Could not open capture output");
        pw_deinit();
        return 1;
    }
    const auto emptyHeader = makeWavHeader(0);
    std::fwrite(emptyHeader.data(), 1, emptyHeader.size(), state.output);

    state.loop = pw_main_loop_new(nullptr);
    if (state.loop == nullptr)
    {
        std::cerr << "Could not create PipeWire main loop.\n";
        std::fclose(state.output);
        pw_deinit();
        return 1;
    }

    state.stream = pw_stream_new_simple(
        pw_main_loop_get_loop(state.loop), "Ella microphone capture",
        pw_properties_new(PW_KEY_MEDIA_TYPE, "Audio", PW_KEY_MEDIA_CATEGORY, "Capture",
                          PW_KEY_MEDIA_ROLE, "Communication", nullptr),
        &StreamEvents, &state);
    if (state.stream == nullptr)
    {
        std::cerr << "Could not create PipeWire capture stream.\n";
        pw_main_loop_destroy(state.loop);
        std::fclose(state.output);
        pw_deinit();
        return 1;
    }

    std::array<std::uint8_t, 1024> podBuffer{};
    spa_pod_builder builder = SPA_POD_BUILDER_INIT(podBuffer.data(), podBuffer.size());
    spa_audio_info_raw format = SPA_AUDIO_INFO_RAW_INIT(.format = SPA_AUDIO_FORMAT_S16_LE,
                                                        .rate = SampleRate, .channels = Channels);
    const spa_pod* parameters[] = {
        spa_format_audio_raw_build(&builder, SPA_PARAM_EnumFormat, &format)};
    const auto flags = static_cast<pw_stream_flags>(
        PW_STREAM_FLAG_AUTOCONNECT | PW_STREAM_FLAG_MAP_BUFFERS | PW_STREAM_FLAG_RT_PROCESS);
    const auto connectResult =
        pw_stream_connect(state.stream, PW_DIRECTION_INPUT, PW_ID_ANY, flags, parameters, 1);
    if (connectResult < 0)
    {
        std::cerr << "Could not connect PipeWire capture stream: " << connectResult << '\n';
        pw_stream_destroy(state.stream);
        pw_main_loop_destroy(state.loop);
        std::fclose(state.output);
        pw_deinit();
        return 1;
    }

    auto* interruptSource =
        pw_loop_add_signal(pw_main_loop_get_loop(state.loop), SIGINT, onSignal, &state);
    auto* terminateSource =
        pw_loop_add_signal(pw_main_loop_get_loop(state.loop), SIGTERM, onSignal, &state);

    std::jthread timer;
    if (options->durationMs > 0)
    {
        timer = std::jthread(
            [&state, duration = options->durationMs](std::stop_token stop)
            {
                const auto deadline =
                    std::chrono::steady_clock::now() + std::chrono::milliseconds(duration);
                while (!stop.stop_requested() && std::chrono::steady_clock::now() < deadline)
                {
                    std::this_thread::sleep_for(std::chrono::milliseconds(20));
                }
                if (!stop.stop_requested())
                {
                    pw_main_loop_quit(state.loop);
                }
            });
    }

    const auto loopResult = pw_main_loop_run(state.loop);
    timer.request_stop();
    const auto finalHeader = makeWavHeader(state.pcmBytes);
    std::fseek(state.output, 0, SEEK_SET);
    std::fwrite(finalHeader.data(), 1, finalHeader.size(), state.output);
    std::fclose(state.output);
    if (interruptSource != nullptr)
    {
        pw_loop_destroy_source(pw_main_loop_get_loop(state.loop), interruptSource);
    }
    if (terminateSource != nullptr)
    {
        pw_loop_destroy_source(pw_main_loop_get_loop(state.loop), terminateSource);
    }
    pw_stream_destroy(state.stream);
    pw_main_loop_destroy(state.loop);
    pw_deinit();
    return loopResult < 0 ? 1 : 0;
}
