cmake_minimum_required(VERSION 3.28)

project(Ella VERSION 0.1.0 LANGUAGES CXX)

option(ELLA_BUILD_TESTS "Build and register Ella tests" ON)
option(ELLA_BUILD_BRAIN "Build the C# brain service" ON)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)

include(CTest)
include(GNUInstallDirs)

if(ELLA_BUILD_BRAIN)
    find_program(DOTNET_EXECUTABLE NAMES dotnet REQUIRED)
    file(GLOB_RECURSE ELLA_BRAIN_SOURCES CONFIGURE_DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/src/brain/Ella.Brain/*.cs"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/brain/Ella.Brain/*.csproj")

    set(ELLA_BRAIN_OUTPUT_DIR "${CMAKE_BINARY_DIR}/brain")
    set(ELLA_BRAIN_EXECUTABLE "${ELLA_BRAIN_OUTPUT_DIR}/Ella.Brain")

    add_custom_command(
        OUTPUT "${ELLA_BRAIN_EXECUTABLE}"
        COMMAND "${CMAKE_COMMAND}" -E make_directory "${ELLA_BRAIN_OUTPUT_DIR}"
        COMMAND "${DOTNET_EXECUTABLE}" publish
                "${CMAKE_CURRENT_SOURCE_DIR}/src/brain/Ella.Brain/Ella.Brain.csproj"
                --configuration $<IF:$<CONFIG:Debug>,Debug,Release>
                --output "${ELLA_BRAIN_OUTPUT_DIR}"
                --nologo
        DEPENDS ${ELLA_BRAIN_SOURCES}
        COMMENT "Publishing Ella.Brain"
        VERBATIM)
    add_custom_target(ella-brain ALL DEPENDS "${ELLA_BRAIN_EXECUTABLE}")
    install(DIRECTORY "${ELLA_BRAIN_OUTPUT_DIR}/"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}/ella/brain"
            USE_SOURCE_PERMISSIONS)

    if(BUILD_TESTING AND ELLA_BUILD_TESTS)
        add_test(NAME brain-self-test
                 COMMAND "${ELLA_BRAIN_EXECUTABLE}" --self-test)
    endif()
else()
    set(ELLA_BRAIN_EXECUTABLE "Ella.Brain")
endif()

add_subdirectory(src/ui/ella-ui)
add_subdirectory(src/native/audio)

install(DIRECTORY profiles/
        DESTINATION "${CMAKE_INSTALL_DATADIR}/ella/profiles")
set(ELLA_DESKTOP_FILE "${CMAKE_CURRENT_BINARY_DIR}/io.ella.Assistant.desktop")
configure_file(packaging/io.ella.Assistant.desktop.in "${ELLA_DESKTOP_FILE}" @ONLY)
install(FILES "${ELLA_DESKTOP_FILE}"
        DESTINATION "${CMAKE_INSTALL_DATADIR}/applications")
install(FILES assets/io.ella.Assistant.svg
        DESTINATION "${CMAKE_INSTALL_DATADIR}/icons/hicolor/scalable/apps")

set(ELLA_PRIVATE_GGML_DIR "${CMAKE_CURRENT_SOURCE_DIR}/.tools/ggml-vulkan/usr/lib/ggml")
if(EXISTS "${ELLA_PRIVATE_GGML_DIR}")
    install(DIRECTORY "${ELLA_PRIVATE_GGML_DIR}/"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}/ella/ggml")
endif()

if(BUILD_TESTING AND ELLA_BUILD_TESTS)
    find_program(DESKTOP_FILE_VALIDATE_EXECUTABLE NAMES desktop-file-validate)
    if(DESKTOP_FILE_VALIDATE_EXECUTABLE)
        add_test(NAME desktop-entry-valid
                 COMMAND "${DESKTOP_FILE_VALIDATE_EXECUTABLE}" "${ELLA_DESKTOP_FILE}")
    endif()
endif()
