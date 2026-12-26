cmake_minimum_required(VERSION 3.20)
project(atlas-kompas-bridge LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

set(KOMPAS_SDK "/opt/ascon/kompas3d-v24/SDK" CACHE PATH "Каталог SDK КОМПАС-3D v24")

add_executable(atlas-kompas-bridge src/main.cpp)
target_include_directories(atlas-kompas-bridge PRIVATE
    "${KOMPAS_SDK}"
    "${KOMPAS_SDK}/include"
)

if(EXISTS "${KOMPAS_SDK}/include/KsAPI.h" OR EXISTS "${KOMPAS_SDK}/KsAPI.h")
    target_compile_definitions(atlas-kompas-bridge PRIVATE HAVE_KSAPI=1)
    # TODO: подключить библиотеку KsAPI вашего выпуска, например:
    # find_library(KSAPI_LIBRARY NAMES KsAPI kompas PATHS "${KOMPAS_SDK}/lib" NO_DEFAULT_PATH)
    # target_link_libraries(atlas-kompas-bridge PRIVATE ${KSAPI_LIBRARY})
    message(STATUS "KsAPI найден в ${KOMPAS_SDK}; включена точка интеграции HAVE_KSAPI")
else()
    message(WARNING "KsAPI.h не найден в ${KOMPAS_SDK}; соберётся каркас без чтения сборки")
endif()
