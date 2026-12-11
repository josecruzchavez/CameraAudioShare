if(NOT DEFINED LIBASPL_SOURCE_DIR)
    message(FATAL_ERROR "LIBASPL_SOURCE_DIR must be provided")
endif()

set(_cmakelists "${LIBASPL_SOURCE_DIR}/CMakeLists.txt")
file(READ "${_cmakelists}" _contents)
set(_original_contents "${_contents}")

string(REPLACE
    "TARGET \"gen\"\n    COMMAND"
    "TARGET \"gen\"\n    POST_BUILD\n    COMMAND"
    _contents "${_contents}"
)
string(REPLACE
    "TARGET \"gen\"\n  COMMAND"
    "TARGET \"gen\"\n  POST_BUILD\n  COMMAND"
    _contents "${_contents}"
)

if(_contents STREQUAL _original_contents
    AND NOT _contents MATCHES "TARGET \"gen\"[ \t]*\n[ \t]*POST_BUILD")
    message(FATAL_ERROR "Could not apply the CMP0175 fix to libASPL")
endif()

if(NOT _contents STREQUAL _original_contents)
    file(WRITE "${_cmakelists}" "${_contents}")
endif()
