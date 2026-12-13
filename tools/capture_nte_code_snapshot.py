"""Prepare an analysis copy using executable pages of an already running NTE.

Requires explicit authorization to inspect that client process. This tool does
not launch it, inject code, write process memory, change protection, enable
debug privileges, or read player heaps. Access denial stops the operation.
The resulting copy is for offline analysis only and must not be launched.
"""
import argparse
import ctypes
from ctypes import wintypes
import hashlib
import json
import mmap
import os
from pathlib import Path
import shutil
import struct

from inspect_nte_client import PeImage

ROOT = Path(__file__).resolve().parents[1]


class ModuleEntry(ctypes.Structure):
    _fields_ = [
        ('dwSize', wintypes.DWORD), ('th32ModuleID', wintypes.DWORD),
        ('th32ProcessID', wintypes.DWORD), ('GlblcntUsage', wintypes.DWORD),
        ('ProccntUsage', wintypes.DWORD), ('modBaseAddr', ctypes.c_void_p),
        ('modBaseSize', wintypes.DWORD), ('hModule', wintypes.HMODULE),
        ('szModule', wintypes.WCHAR * 256), ('szExePath', wintypes.WCHAR * 260),
    ]


def capture(pid, client, output, expected_hash):
    if os.name != 'nt':
        raise RuntimeError('This read-only collector requires Windows')
    if pid <= 0 or client.name.lower() != 'htgame.exe':
        raise ValueError('Specify the HTGame.exe process and its matching executable')
    client = client.resolve(strict=True)
    output = output.resolve()
    if not output.is_relative_to((ROOT / '.local').resolve()):
        raise ValueError('Analysis copies must remain under this project .local directory')
    if output == client or output.exists() or output.with_suffix(output.suffix + '.partial').exists():
        raise ValueError('Use a new output filename; existing inputs/outputs are not overwritten')
    with client.open('rb') as source:
        digest = hashlib.file_digest(source, 'sha256').hexdigest()
    if digest.lower() != expected_hash.lower():
        raise ValueError('Client hash changed; inspect the new input before collecting')
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
    kernel.QueryFullProcessImageNameW.restype = wintypes.BOOL
    kernel.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    kernel.Module32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(ModuleEntry)]
    kernel.Module32FirstW.restype = wintypes.BOOL
    kernel.Module32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(ModuleEntry)]
    kernel.Module32NextW.restype = wintypes.BOOL
    kernel.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
    kernel.ReadProcessMemory.restype = wintypes.BOOL
    # QUERY_LIMITED_INFORMATION | VM_READ only. Never escalate or change privileges.
    process = kernel.OpenProcess(0x1000 | 0x0010, False, pid)
    if not process:
        raise ctypes.WinError(ctypes.get_last_error())
    snapshot = None
    try:
        name = ctypes.create_unicode_buffer(32768)
        length = wintypes.DWORD(len(name))
        if not kernel.QueryFullProcessImageNameW(process, 0, name, ctypes.byref(length)):
            raise ctypes.WinError(ctypes.get_last_error())
        if os.path.normcase(str(Path(name.value).resolve())) != os.path.normcase(str(client)):
            raise ValueError('PID executable does not match the explicitly selected client')
        snapshot = kernel.CreateToolhelp32Snapshot(0x00000008 | 0x00000010, pid)
        if snapshot == ctypes.c_void_p(-1).value:
            snapshot = None
            raise ctypes.WinError(ctypes.get_last_error())
        entry = ModuleEntry(); entry.dwSize = ctypes.sizeof(entry)
        found = kernel.Module32FirstW(snapshot, ctypes.byref(entry))
        module_base = None
        while found:
            if os.path.normcase(str(Path(entry.szExePath).resolve())) == os.path.normcase(str(client)):
                module_base, module_size = entry.modBaseAddr, entry.modBaseSize
                break
            found = kernel.Module32NextW(snapshot, ctypes.byref(entry))
        if module_base is None:
            raise ValueError('The matching main module was not enumerated; no fallback scan attempted')

        def read(address, size):
            buffer = ctypes.create_string_buffer(size)
            received = ctypes.c_size_t()
            if not kernel.ReadProcessMemory(process, address, buffer, size, ctypes.byref(received)):
                raise ctypes.WinError(ctypes.get_last_error())
            if received.value != size:
                raise OSError('Incomplete process read; collection stopped')
            return buffer.raw

        with client.open('rb') as source, mmap.mmap(source.fileno(), 0, access=mmap.ACCESS_READ) as data:
            image = PeImage(data)
            if image.image_size != module_size:
                raise ValueError('Mapped image size differs from the selected file')
            header = read(module_base, 4096)
            live_pe = struct.unpack_from('<I', header, 60)[0]
            if live_pe != image.pe_offset or struct.unpack_from('<I', header, live_pe + 8)[0] != image.timestamp:
                raise ValueError('Mapped PE identity differs from the file')
            output.parent.mkdir(parents=True, exist_ok=True)
            partial = output.with_suffix(output.suffix + '.partial')
            shutil.copy2(client, partial)
            captured = []
            changed_bytes = 0
            with partial.open('r+b') as target:
                for rva, _, raw, raw_size, flags in image.sections:
                    if not flags & 0x20000000 or not raw_size:
                        continue
                    for offset in range(0, raw_size, 64 * 1024):
                        size = min(64 * 1024, raw_size - offset)
                        code = read(module_base + rva + offset, size)
                        changed_bytes += sum(a != b for a, b in zip(code, data[raw + offset:raw + offset + size]))
                        target.seek(raw + offset); target.write(code)
                    captured.append((rva, raw_size))
                # Normalize only DIR64 relocations within captured code back to the preferred base.
                relocations = 0
                delta = module_base - image.base
                if delta and image.relocation_rva and image.relocation_size:
                    cursor = image.offset(image.base + image.relocation_rva, image.relocation_size)
                    end = cursor + image.relocation_size
                    while cursor < end:
                        page, block = struct.unpack_from('<II', data, cursor)
                        if block < 8 or block & 1 or cursor + block > end:
                            raise ValueError('Invalid relocation block; incomplete output is not promoted')
                        for position in range(cursor + 8, cursor + block, 2):
                            item = struct.unpack_from('<H', data, position)[0]
                            rva = page + (item & 0xFFF)
                            if item >> 12 != 10 or not any(start <= rva and rva + 8 <= start + size for start, size in captured):
                                continue
                            file_offset = image.offset(image.base + rva, 8)
                            target.seek(file_offset)
                            value = struct.unpack('<Q', target.read(8))[0]
                            target.seek(file_offset); target.write(struct.pack('<Q', (value - delta) & 0xFFFFFFFFFFFFFFFF))
                            relocations += 1
                        cursor += block
            partial.rename(output)
            with output.open('rb') as generated:
                output_hash = hashlib.file_digest(generated, 'sha256').hexdigest()
            report = {'pid': pid, 'source': str(client), 'source_sha256': digest,
                      'output': str(output), 'output_sha256': output_hash,
                      'module_base': hex(module_base), 'preferred_base': hex(image.base),
                      'executable_sections': captured, 'changed_code_bytes_before_relocations': changed_bytes,
                      'normalized_dir64_relocations': relocations,
                      'process_access': ['QUERY_LIMITED_INFORMATION', 'VM_READ'],
                      'client_launched': False, 'client_modified': False, 'injection': False,
                      'player_heaps_collected': False, 'analysis_copy_only_do_not_launch': True}
            output.with_suffix('.analysis.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
            print(json.dumps(report, indent=2))
    finally:
        if snapshot:
            kernel.CloseHandle(snapshot)
        kernel.CloseHandle(process)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pid', type=int, required=True)
    parser.add_argument('--client', type=Path, required=True)
    parser.add_argument('--sha256', required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    capture(args.pid, args.client, args.output, args.sha256)


if __name__ == '__main__':
    main()
