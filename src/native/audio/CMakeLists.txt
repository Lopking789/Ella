find_package(PkgConfig REQUIRED)
pkg_check_modules(PIPEWIRE REQUIRED IMPORTED_TARGET libpipewire-0.3)

add_executable(ella-audio-capture PipeWireCapture.cpp)
add_executable(ella-audio-playback PipeWirePlayback.cpp)
target_compile_features(ella-audio-capture PRIVATE cxx_std_23)
target_compile_features(ella-audio-playback PRIVATE cxx_std_23)
target_compile_options(ella-audio-capture PRIVATE
    $<$<CXX_COMPILER_ID:GNU,Clang>:-Wall;-Wextra;-Wpedantic;-Wconversion;-Wshadow>)
target_compile_options(ella-audio-playback PRIVATE
    $<$<CXX_COMPILER_ID:GNU,Clang>:-Wall;-Wextra;-Wpedantic;-Wconversion;-Wshadow>)
target_link_libraries(ella-audio-capture PRIVATE PkgConfig::PIPEWIRE)
target_link_libraries(ella-audio-playback PRIVATE PkgConfig::PIPEWIRE)

install(TARGETS ella-audio-capture ella-audio-playback
        RUNTIME DESTINATION "${CMAKE_INSTALL_LIBDIR}/ella")

if(BUILD_TESTING AND ELLA_BUILD_TESTS)
    add_test(NAME native-audio-self-test COMMAND ella-audio-capture --self-test)
    add_test(NAME native-playback-self-test COMMAND ella-audio-playback --self-test)
endif()
