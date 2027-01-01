#pragma once
#include <stdio.h>
#include <sys/stat.h>
FILE* richemu_fopen(const char* name, const char* mode);
#define fopen richemu_fopen
