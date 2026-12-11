cmake_minimum_required(VERSION 3.24)
project(GDWVirtualMicrophone LANGUAGES CXX)

include(FetchContent)

FetchContent_Declare(
    libASPL
    GIT_REPOSITORY https://github.com/gavv/libASPL.git
    GIT_TAG 633e0f70203edd87d320fc5a3cae901e1363aac5
    PATCH_COMMAND
        "${CMAKE_COMMAND}"
        "-DLIBASPL_SOURCE_DIR=<SOURCE_DIR>"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/PatchLibASPL.cmake"
)
FetchContent_MakeAvailable(libASPL)

set(DRIVER_NAME GDWVirtualMicrophone)
set(DRIVER_IDENTIFIER com.gdw.sharecameraaudio.virtual-microphone)
set(DRIVER_UID 9F7DFF9A-2175-4A18-B7E6-C63F3F8C0D2A)

add_library(${DRIVER_NAME} MODULE Driver.cpp)
target_compile_features(${DRIVER_NAME} PRIVATE cxx_std_17)
target_link_libraries(${DRIVER_NAME} PRIVATE libASPL "-framework CoreFoundation")
set_target_properties(${DRIVER_NAME} PROPERTIES
    BUNDLE TRUE
    BUNDLE_EXTENSION driver
    PREFIX ""
    SUFFIX ""
    MACOSX_BUNDLE TRUE
    MACOSX_BUNDLE_BUNDLE_NAME "${DRIVER_NAME}"
    MACOSX_BUNDLE_BUNDLE_VERSION "1"
    MACOSX_BUNDLE_SHORT_VERSION_STRING "1.0"
    MACOSX_BUNDLE_GUI_IDENTIFIER "${DRIVER_IDENTIFIER}"
    MACOSX_BUNDLE_INFO_PLIST "${CMAKE_CURRENT_SOURCE_DIR}/Info.plist.in"
)
configure_file(Info.plist.in Info.plist @ONLY)
