/* SPDX-License-Identifier: LGPL-2.1-or-later */
#pragma once

#include <stdio.h>
#include "libavutil/file.h"
#include "libavformat/avformat.h"

int minirp_asset_open(AVIOContext **io, const char *url, int flags,
                      const AVIOInterruptCB *interrupt, AVDictionary **options);
int minirp_asset_close(AVIOContext *io);
int minirp_asset_closep(AVIOContext **io);
int minirp_asset_open_context(AVFormatContext *ctx, AVIOContext **io, const char *url,
                              int flags, AVDictionary **options);
int minirp_asset_close_context(AVFormatContext *ctx, AVIOContext *io);
FILE *minirp_asset_fopen(const char *url, const char *mode);
const char *minirp_asset_read_path(const char *url);
int minirp_asset_map(const char *url, uint8_t **buffer, size_t *size, int offset, void *log);
