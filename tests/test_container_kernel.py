import gzip
import importlib.util
from pathlib import Path
import struct
import unittest


spec = importlib.util.spec_from_file_location(
    "extract_arm64_kernel",
    Path(__file__).resolve().parents[1] / "eng/container/extract-arm64-kernel.py",
)
kernel = importlib.util.module_from_spec(spec)
spec.loader.exec_module(kernel)


def linux_image():
    data = bytearray(128)
    data[56:60] = b"ARM\x64"
    return bytes(data)


def zboot(image):
    payload = gzip.compress(image)
    header = bytearray(64)
    header[:8] = b"MZ\x00\x00zimg"
    struct.pack_into("<II", header, 8, len(header), len(payload))
    header[24:29] = b"gzip\x00"
    header[56:60] = b"\xcd\x23\x82\x81"
    return bytes(header) + payload


class KernelTests(unittest.TestCase):
    def test_raw_and_compressed_arm_images(self):
        image = linux_image()
        for data in (image, gzip.compress(image), zboot(image)):
            self.assertEqual(kernel.kernel_image(data), image)

    def test_reject_truncated_wrapper(self):
        with self.assertRaises(ValueError):
            kernel.kernel_image(zboot(linux_image())[:-1])

    def test_reject_wrong_payload_architecture(self):
        with self.assertRaises(ValueError):
            kernel.kernel_image(zboot(bytes(128)))

    def test_reject_wrong_wrapper_magic(self):
        data = bytearray(zboot(linux_image()))
        data[56:60] = bytes(4)
        with self.assertRaises(ValueError):
            kernel.kernel_image(data)


if __name__ == "__main__":
    unittest.main()
