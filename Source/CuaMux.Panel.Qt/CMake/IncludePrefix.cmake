# Ninja compares /showIncludes output byte for byte. With a redirected console
# CMake's code page conversion can corrupt a localized prefix and lose all headers.
set(probe "${CMAKE_CURRENT_BINARY_DIR}/CMakeFiles/PanelIncludeProbe")
file(MAKE_DIRECTORY "${probe}")
file(WRITE "${probe}/PanelProbe.h" "\n")
file(WRITE "${probe}/PanelProbe.cpp" "#include \"PanelProbe.h\"\n")
execute_process(COMMAND "${CMAKE_CXX_COMPILER}" /nologo /showIncludes /c PanelProbe.cpp
    WORKING_DIRECTORY "${probe}" OUTPUT_VARIABLE includes ERROR_QUIET
    RESULT_VARIABLE result ENCODING NONE)
if(result EQUAL 0 AND includes MATCHES "(^|\n)([^\r\n]+[ \t]+)[A-Za-z]:[/\\\\][^\r\n]*PanelProbe\\.h")
    set(CMAKE_CL_SHOWINCLUDES_PREFIX "${CMAKE_MATCH_2}")
endif()
