cmake_minimum_required(VERSION 3.21)
project(CuaMuxPanelQt LANGUAGES CXX)
include(CTest)
if(CMAKE_CXX_COMPILER_ID STREQUAL "MSVC" AND CMAKE_GENERATOR MATCHES "^Ninja")
    include(CMake/IncludePrefix.cmake)
endif()
find_package(Qt6 6.9 REQUIRED COMPONENTS Core)

set(schema "${CMAKE_CURRENT_SOURCE_DIR}/../../Protocol/PanelSchema.json")
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${schema}")
file(READ "${schema}" PANEL_SCHEMA)
configure_file(Protocol/Schema.h.in Schema.h @ONLY)

add_library(CuaMuxPanelProtocol STATIC
    Protocol/StrictJson.cpp Protocol/PanelWire.cpp Protocol/Commands.cpp Protocol/Connection.cpp)
target_compile_features(CuaMuxPanelProtocol PUBLIC cxx_std_17)
target_include_directories(CuaMuxPanelProtocol PUBLIC Protocol PRIVATE "${CMAKE_CURRENT_BINARY_DIR}")
target_link_libraries(CuaMuxPanelProtocol PUBLIC Qt6::Core)
if(MSVC)
    target_compile_options(CuaMuxPanelProtocol PRIVATE /utf-8 /W4 /permissive-)
endif()

option(CUAMUX_BUILD_PANEL "Build the private desktop panel executable" ${WIN32})
if(CUAMUX_BUILD_PANEL OR BUILD_TESTING)
    find_package(Qt6 6.9 REQUIRED COMPONENTS Widgets)
    add_library(CuaMuxPanelViews STATIC
        Views/Design.cpp Views/Glyphs.cpp Views/Navigation.cpp
        Views/SessionsView.cpp Views/GroupView.cpp Views/GroupReview.cpp
        Views/PermissionsView.cpp Views/SettingsView.cpp Views/RuntimeView.cpp
        Models/Languages.cpp Models/Indicators.cpp
        Models/SettingsDraft.cpp Models/PermissionMatrix.cpp)
    qt_add_resources(CuaMuxPanelViews PanelMarks PREFIX "/Marks" BASE "Views/Assets"
        FILES Views/Assets/Up.xpm Views/Assets/Down.xpm Views/Assets/Tick.xpm)
    target_include_directories(CuaMuxPanelViews PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}")
    target_link_libraries(CuaMuxPanelViews PUBLIC Qt6::Widgets CuaMuxPanelProtocol)
    if(MSVC)
        target_compile_options(CuaMuxPanelViews PRIVATE /utf-8 /W4 /permissive-)
    endif()
    if(WIN32)
        install(FILES "$<TARGET_FILE:Qt6::Core>" "$<TARGET_FILE:Qt6::Gui>"
                      "$<TARGET_FILE:Qt6::Widgets>" DESTINATION .)
        install(FILES "$<TARGET_FILE:Qt6::QWindowsIntegrationPlugin>" DESTINATION platforms)
        install(FILES "$<TARGET_FILE:Qt6::QICOPlugin>" DESTINATION imageformats)
        file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/qt.conf" "[Paths]\nPrefix=.\nPlugins=.\n")
        install(FILES "${CMAKE_CURRENT_BINARY_DIR}/qt.conf" DESTINATION .)
    endif()
endif()

if(CUAMUX_BUILD_PANEL)
    if(WIN32)
        add_executable(CuaMux.Panel WIN32 App/Main.cpp App/PanelWindow.cpp Platforms/Windows/WindowsLink.cpp
                       Platforms/Windows/WindowsTray.cpp)
        target_link_libraries(CuaMux.Panel PRIVATE CuaMuxPanelViews advapi32 shell32 user32)
    elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        add_executable(CuaMux.Panel App/Main.cpp App/PanelWindow.cpp Platforms/Linux/LinuxLink.cpp
                       Platforms/Linux/LinuxTray.cpp)
        target_link_libraries(CuaMux.Panel PRIVATE CuaMuxPanelViews)
        target_compile_options(CuaMux.Panel PRIVATE -Wall -Wextra -Wpedantic)
    else()
        message(FATAL_ERROR "No authenticated panel transport on this platform. Build the view fixture instead.")
    endif()
    if(MSVC)
        target_compile_options(CuaMux.Panel PRIVATE /utf-8 /W4 /permissive-)
    endif()
    install(TARGETS CuaMux.Panel RUNTIME DESTINATION .)
    install(DIRECTORY ../CuaMux.Panel/Languages DESTINATION . FILES_MATCHING PATTERN "*.json")
    foreach(status IN ITEMS Standby Idle Active Paused Stopped)
        foreach(badge IN ITEMS "" Broker Pending Warning)
            install(FILES "../CuaMux.Panel/Assets/Icons/${status}${badge}.ico" DESTINATION Assets/Icons)
        endforeach()
    endforeach()
endif()

if(BUILD_TESTING)
    add_subdirectory(../../Tests/CuaMux.Panel.Qt.Tests PanelTests)
endif()
