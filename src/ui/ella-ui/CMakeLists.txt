find_package(Qt6 6.6 REQUIRED COMPONENTS Widgets Network Concurrent)
find_package(PkgConfig REQUIRED)
pkg_check_modules(LIBPORTAL IMPORTED_TARGET libportal)

qt_standard_project_setup()

qt_add_executable(ella-ui
    main.cpp
    MainWindow.cpp
    MainWindow.hpp
    ModelLibrary.cpp
    ModelLibrary.hpp
    DesignTokens.hpp
    DesktopIntegration.cpp
    DesktopIntegration.hpp
    EllaTheme.cpp
    EllaTheme.hpp
    PresentationState.hpp
    UiComponents.cpp
    UiComponents.hpp
    EllaCoreWidget.cpp
    EllaCoreWidget.hpp
    BrainConnection.cpp
    BrainConnection.hpp
    GlobalShortcutPortal.cpp
    GlobalShortcutPortal.hpp)

target_link_libraries(ella-ui PRIVATE Qt6::Widgets Qt6::Network Qt6::Concurrent)
if(LIBPORTAL_FOUND)
    target_link_libraries(ella-ui PRIVATE PkgConfig::LIBPORTAL)
    target_compile_definitions(ella-ui PRIVATE ELLA_HAVE_LIBPORTAL=1)
endif()
target_compile_features(ella-ui PRIVATE cxx_std_23)
target_compile_options(ella-ui PRIVATE
    $<$<CXX_COMPILER_ID:GNU,Clang>:-Wall;-Wextra;-Wpedantic;-Wconversion;-Wshadow>)
target_compile_definitions(ella-ui PRIVATE
    ELLA_BUILD_BRAIN_PATH="${ELLA_BRAIN_EXECUTABLE}"
    ELLA_INSTALL_LIBDIR="${CMAKE_INSTALL_LIBDIR}"
    ELLA_DEV_PROFILES_PATH="${CMAKE_SOURCE_DIR}/profiles"
    ELLA_DEV_GGML_BACKEND_PATH="${CMAKE_SOURCE_DIR}/.tools/ggml-vulkan/usr/lib/ggml")

if(TARGET ella-brain)
    add_dependencies(ella-ui ella-brain)
endif()

install(TARGETS ella-ui RUNTIME DESTINATION bin)

if(BUILD_TESTING AND ELLA_BUILD_TESTS)
    add_executable(ella-model-library-test
        ../../../tests/ModelLibraryTest.cpp ModelLibrary.cpp)
    target_include_directories(ella-model-library-test PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
    target_link_libraries(ella-model-library-test PRIVATE Qt6::Core)
    add_test(NAME model-library-discovery COMMAND ella-model-library-test)
endif()

if(BUILD_TESTING AND ELLA_BUILD_TESTS AND TARGET ella-brain)
    find_package(Qt6 REQUIRED COMPONENTS Test)
    qt_add_executable(ella-model-library-ui-test
        ../../../tests/ModelLibraryUiTest.cpp
        MainWindow.cpp MainWindow.hpp ModelLibrary.cpp UiComponents.cpp UiComponents.hpp
        DesktopIntegration.cpp DesktopIntegration.hpp
        EllaCoreWidget.cpp EllaCoreWidget.hpp DesignTokens.hpp EllaTheme.cpp EllaTheme.hpp PresentationState.hpp
        BrainConnection.cpp BrainConnection.hpp
        GlobalShortcutPortal.cpp GlobalShortcutPortal.hpp)
    target_include_directories(ella-model-library-ui-test PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
    target_link_libraries(ella-model-library-ui-test PRIVATE Qt6::Widgets Qt6::Network Qt6::Concurrent Qt6::Test)
    target_compile_definitions(ella-model-library-ui-test PRIVATE
        ELLA_BUILD_BRAIN_PATH="${ELLA_BRAIN_EXECUTABLE}"
        ELLA_INSTALL_LIBDIR="${CMAKE_INSTALL_LIBDIR}"
        ELLA_DEV_PROFILES_PATH="${CMAKE_SOURCE_DIR}/profiles"
        ELLA_DEV_GGML_BACKEND_PATH="${CMAKE_SOURCE_DIR}/.tools/ggml-vulkan/usr/lib/ggml")
    add_dependencies(ella-model-library-ui-test ella-brain)
    add_test(NAME model-library-ui-switching COMMAND ella-model-library-ui-test)
    set_tests_properties(model-library-ui-switching PROPERTIES TIMEOUT 40 ENVIRONMENT "QT_QPA_PLATFORM=offscreen")
    add_test(NAME milestone1-ui-brain-streaming
             COMMAND ella-ui
                     --smoke-test
                     --brain "${ELLA_BRAIN_EXECUTABLE}")
    set_tests_properties(milestone1-ui-brain-streaming PROPERTIES
        TIMEOUT 20
        ENVIRONMENT "QT_QPA_PLATFORM=offscreen;ELLA_BRAIN_BACKEND=mock")
    add_test(NAME local-adult-roleplay-confirmed
             COMMAND ella-ui
                     --smoke-test
                     --brain "${ELLA_BRAIN_EXECUTABLE}")
    set_tests_properties(local-adult-roleplay-confirmed PROPERTIES
        TIMEOUT 20
        ENVIRONMENT "QT_QPA_PLATFORM=offscreen;ELLA_BRAIN_BACKEND=mock;ELLA_SMOKE_MODE=LOCAL — ADULT ROLEPLAY;ELLA_SMOKE_ADULT_ENABLED=true;ELLA_SMOKE_PROMPT=Begin a warm, non-explicit fictional dinner-date scene between two consenting 30-year-old adults.")
endif()
