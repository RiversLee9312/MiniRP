"""Extract the ARM64 Linux Image for the QEMU direct-kernel boot path."""

import gzip
import lzma
from pathlib import Path
import struct
import subprocess
import sys


def unpack(data):
    if data.startswith(b"MZ\x00\x00zimg"):
        # Linux drivers/firmware/efi/libstub/zboot-header.S and Makefile.zboot
        # define the EFI wrapper's offset, compressed size and compressor.
        if len(data) < 64 or data[56:60] != b"\xcd\x23\x82\x81":
            raise ValueError("Invalid EFI zboot header.")
        offset, size = struct.unpack_from("<II", data, 8)
        if offset < 64 or size == 0 or offset + size > len(data):
            raise ValueError("Invalid EFI zboot payload bounds.")
        compression = data[24:56].split(b"\x00", 1)[0]
        data = data[offset:offset + size]
        if compression == b"gzip":
            return gzip.decompress(data)
        if compression == b"zstd":
            return subprocess.check_output(["zstd", "-dc"], input=data)
        raise ValueError("Unsupported EFI zboot compression.")
    if data.startswith(b"\x1f\x8b"):
        return gzip.decompress(data)
    if data.startswith(b"\xfd7zXZ\x00"):
        return lzma.decompress(data)
    if data.startswith(b"\x28\xb5\x2f\xfd"):
        return subprocess.check_output(["zstd", "-dc"], input=data)
    return data


def kernel_image(data):
    image = unpack(data)
    if len(image) < 64 or image[56:60] != b"ARM\x64":
        raise ValueError("Expected a direct-boot ARM64 Linux Image.")
    return image


if __name__ == "__main__":
    Path(sys.argv[2]).write_bytes(kernel_image(Path(sys.argv[1]).read_bytes()))
