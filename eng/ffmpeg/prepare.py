#!/usr/bin/env python3
# SPDX-License-Identifier: LGPL-2.1-or-later
"""Wire Asset I/O into the FFmpeg 8.1.3 CLI and x264."""
import re
import shutil
import sys
from pathlib import Path


scripts = Path(__file__).parent
root = Path(sys.argv[1]) / "fftools"
for name in ("asset_io.c", "asset_io.h", "asset_paths.h"):
    shutil.copyfile(scripts / name, root / name)


def replace(path, changes):
    path = root / path
    text = path.read_text(encoding="utf-8")
    for original, replacement in changes:
        if text.count(original) != 1:
            raise SystemExit(f"Unexpected CLI source for {path.name}: {original}")
        text = text.replace(original, replacement)
    path.write_text(text, encoding="utf-8")


# image2 normally probes sequence members using the host filesystem. Resolve
# exact names against the same Asset bindings that service its AVIO reads.
shutil.copyfile(scripts / "asset_paths.h", root.parent / "libavformat/minirp_asset_paths.h")
replace("../libavformat/img2dec.c", [
    ('#include "img2.h"', '#include "img2.h"\n#include "minirp_asset_paths.h"'),
    ("avio_check(filename.str, AVIO_FLAG_READ) > 0",
     "minirp_asset_path(filename.str, strlen(filename.str), 0) != NULL"),
    ("avio_check(filename.str, AVIO_FLAG_READ) <= 0",
     "minirp_asset_path(filename.str, strlen(filename.str), 0) == NULL"),
    ("avio_check(s1->url, AVIO_FLAG_READ) > 0",
     "minirp_asset_path(s1->url, strlen(s1->url), 0) != NULL"),
    ("        av_bprint_finalize(&filename, NULL);\n\n        if (par->codec_id", "        if (par->codec_id"),
    ("        if (par->codec_id == AV_CODEC_ID_RAWVIDEO && !par->width)",
     "        av_bprint_finalize(&filename, NULL);\n        if (par->codec_id == AV_CODEC_ID_RAWVIDEO && !par->width)"),
    ("    s1->ctx_flags |= AVFMTCTX_NOHEADER;",
     "    if (s->pattern_type == PT_GLOB || s->ts_from_file) return AVERROR(ENOSYS);\n"
     "    s1->ctx_flags |= AVFMTCTX_NOHEADER;"),
])

# Some MediaCodec drivers announce the output format after EOS has been queued.
# Consume these notifications inside the decoder. The CLI cannot feed another
# packet once draining has started.
replace("../libavcodec/mediacodecdec_common.c", [
    ("    index = ff_AMediaCodec_dequeueOutputBuffer(codec, &info, output_dequeue_timeout_us);",
     "dequeue_output:\n    index = ff_AMediaCodec_dequeueOutputBuffer(codec, &info, output_dequeue_timeout_us);"),
    ("                                        output_dequeue_timeout_us / 1000);",
     "                                        output_dequeue_timeout_us / 1000);\n            return AVERROR(ETIMEDOUT);"),
    ("    if (s->draining && s->eos)\n        return AVERROR_EOF;\n    return AVERROR(EAGAIN);",
     "    if (s->draining && s->eos)\n        return AVERROR_EOF;\n    if (s->draining) goto dequeue_output;\n    return AVERROR(EAGAIN);"),
])

# Filters with auxiliary files must use the same host bindings as the CLI.
filters = root.parent / "libavfilter"
for name in ("asset_io.c", "asset_io.h", "asset_paths.h"):
    shutil.copyfile(scripts / name, filters / name)
replace(filters / "Makefile", [("OBJS = allfilters.o", "OBJS = asset_io.o allfilters.o")])


def filter_source(name, changes):
    path = filters / (name + ".c")
    replace(path, changes)
    path.write_text('#include "asset_io.h"\n' + path.read_text(), encoding="utf-8")


for name in ("af_loudnorm", "vf_paletteuse", "vf_deshake", "af_arnndn", "vf_curves",
             "vf_selectivecolor", "vf_lut3d", "vf_psnr", "vf_ssim", "textutils"):
    path = filters / (name + ".c")
    source = path.read_text()
    updated = source.replace("avpriv_fopen_utf8(", "minirp_asset_fopen(").replace("av_file_map(", "minirp_asset_map(")
    if source == updated:
        raise SystemExit(f"Missing expected file access in {name}")
    path.write_text('#include "asset_io.h"\n' + updated, encoding="utf-8")

filter_source("vf_drawtext", [
    ("err = FT_New_Face", "path = minirp_asset_read_path(path);\n    if (!path) return AVERROR(EACCES);\n    err = FT_New_Face"),
])
filter_source("vf_subtitles", [
    ("ass_set_fonts_dir(ass->library, ass->fontsdir);",
     "if (ass->fontsdir) {\n        uint8_t *font;\n        size_t length;\n"
     "        int ret = minirp_asset_map(ass->fontsdir, &font, &length, 0, ctx);\n        if (ret < 0) return ret;\n"
     "        if (length <= INT_MAX) ass_add_font(ass->library, ass->fontsdir, (char *)font, (int)length);\n"
     "        av_file_unmap(font, length);\n        if (length > INT_MAX) return AVERROR(EFBIG);\n    }"),
    ("ass->track = ass_read_file(ass->library, ass->filename, NULL);",
     "const char *path = minirp_asset_read_path(ass->filename);\n"
     "    if (!path) return AVERROR(EACCES);\n    ass->track = ass_read_file(ass->library, (char *)path, NULL);"),
    ("ret = avformat_open_input(&fmt, ass->filename", "fmt = avformat_alloc_context();\n"
     "    if (!fmt) return AVERROR(ENOMEM);\n    fmt->io_open = minirp_asset_open_context;\n"
     "    fmt->io_close2 = minirp_asset_close_context;\n    ret = avformat_open_input(&fmt, ass->filename"),
])
subtitles = filters / "vf_subtitles.c"
source = subtitles.read_text()
default_fonts = "ass_set_fonts(ass->renderer, NULL, NULL, 1, NULL, 1);"
assert source.count(default_fonts) == 2
subtitles.write_text(source.replace(default_fonts, "#ifdef __ANDROID__\n    ass_set_fonts(ass->renderer, "
    '\"/system/fonts/Roboto-Regular.ttf\", \"Roboto\", 1, NULL, 1);\n#else\n    ' + default_fonts + "\n#endif"))

filter_source("af_whisper", [
    ("wctx->ctx_wsp = whisper_init_from_file_with_params(wctx->model_path",
     "const char *path = minirp_asset_read_path(wctx->model_path);\n    if (!path) return AVERROR(EACCES);\n"
     "    wctx->ctx_wsp = whisper_init_from_file_with_params(path"),
    ("wctx->ctx_vad = whisper_vad_init_from_file_with_params(wctx->vad_model_path",
     "path = minirp_asset_read_path(wctx->vad_model_path);\n        if (!path) return AVERROR(EACCES);\n"
     "        wctx->ctx_vad = whisper_vad_init_from_file_with_params(path"),
    ("avio_open(&wctx->avio_context, dst, AVIO_FLAG_WRITE)", "minirp_asset_open(&wctx->avio_context, dst, AVIO_FLAG_WRITE, NULL, NULL)"),
    ("avio_closep(&wctx->avio_context)", "minirp_asset_closep(&wctx->avio_context)"),
])
filter_source("vf_ocr", [
    ("if (TessBaseAPIInit3(s->tess, s->datapath, s->language) == -1) {",
     "uint8_t *data = NULL;\n    size_t length = 0;\n"
     "    if (!s->datapath || !s->language || strspn(s->language, \"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_\") != strlen(s->language)) return AVERROR(EINVAL);\n"
     "    int ret = minirp_asset_map(s->datapath, &data, &length, 0, ctx);\n    if (ret < 0) return ret;\n"
     "    ret = length > INT_MAX ? -1 : TessBaseAPIInit5(s->tess, (const char *)data, (int)length, s->language, OEM_DEFAULT, NULL, 0, NULL, NULL, 0, 0);\n"
     "    av_file_unmap(data, length);\n    if (ret < 0) {"),
])

contexts = (
    ("ffmpeg_demux.c", "    if (o->audio_sample_rate.nb_opt) {", "ic"),
    ("ffmpeg_mux_init.c", "    mux->fc = oc;", "oc"),
    ("ffprobe.c", "    err = set_decoders(fmt_ctx);", "fmt_ctx"),
)
for name, marker, ctx in contexts:
    replace(name, [(marker, f"    {ctx}->io_open = minirp_asset_open_context;\n"
                            f"    {ctx}->io_close2 = minirp_asset_close_context;\n{marker}")])

replace("ffmpeg_mux_init.c", [
    ('                    av_opt_set(video_enc, "stats", logfilename,\n'
     '                               AV_OPT_SEARCH_CHILDREN);',
     '                    av_opt_set(video_enc, "stats",\n'
     '                               ost->logfile_prefix && av_strstart(ost->logfile_prefix, "minirp://assets/", NULL) &&\n'
     '                               !strcmp(video_enc->codec->name, "libx264") ? ost->logfile_prefix : logfilename,\n'
     '                               AV_OPT_SEARCH_CHILDREN);'),
])

for path in root.rglob("*.c"):
    if path.name == "asset_io.c":
        continue
    text = path.read_text(encoding="utf-8")
    updated = re.sub(r"\bavio_open\(([^;\n]*?),\s*(AVIO_FLAG_(?:READ|WRITE))\)",
                     r"minirp_asset_open(\1, \2, NULL, NULL)", text)
    for old, new in (
        ("avio_open2", "minirp_asset_open"), ("avio_close", "minirp_asset_close"),
        ("avio_closep", "minirp_asset_closep"), ("fopen_utf8", "minirp_asset_fopen"),
        ("fopen", "minirp_asset_fopen"),
    ):
        updated = re.sub(rf"\b{old}(?=\()", new, updated)
    if updated != text or path.name in {"ffmpeg_demux.c", "ffmpeg_mux_init.c", "ffprobe.c"}:
        updated = updated.replace('#include "config.h"', '#include "config.h"\n#include "fftools/asset_io.h"', 1) \
            if '#include "config.h"' in updated else '#include "fftools/asset_io.h"\n' + updated
        path.write_text(updated, encoding="utf-8")

replace("Makefile", [
    ("fftools/cmdutils.o fftools/opt_common.o", "fftools/asset_io.o fftools/cmdutils.o fftools/opt_common.o"),
])

common = Path(sys.argv[2]) / "common"
shutil.copyfile(scripts / "asset_paths.h", common / "minirp_asset_paths.h")
shutil.copyfile(scripts / "x264_asset_io.h", common / "minirp_x264_asset_io.h")
replace(common.resolve() / "osdep.h", [
    ("/* mdate: return the current date in microsecond */",
     '#include "minirp_x264_asset_io.h"\n\n/* mdate: return the current date in microsecond */'),
])
