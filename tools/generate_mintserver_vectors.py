"""Run the Rust reference in an isolated source copy to generate differential fixtures."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def reference_digest(reference):
    digest = hashlib.sha256()
    files = [path for path in reference.rglob('*') if path.is_file() and
             (path.suffix in ('.rs', '.toml', '.fbs', '.json') or path.name in ('Cargo.lock', 'LICENSE'))]
    for path in sorted(files, key=lambda path: path.relative_to(reference).as_posix()):
        relative = path.relative_to(reference).as_posix().encode()
        digest.update(relative + b'\0' + hashlib.sha256(path.read_bytes()).digest())
    return digest.hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--reference', type=Path, required=True, help='Path to a separate fadia-rs source snapshot')
    parser.add_argument('--output', type=Path, default=ROOT / 'tests/MintServer.Tests/Fixtures/mintserver-wire.json')
    parser.add_argument('--check', action='store_true', help='Check the fixture source fingerprint without running Rust')
    args = parser.parse_args()
    reference = args.reference.resolve()
    if not (reference / 'Cargo.toml').is_file() or not (reference / 'assets').is_dir():
        parser.error('--reference must point to the Rust workspace with its original assets')
    fingerprint = reference_digest(reference)
    if args.check:
        fixture = json.loads(args.output.read_text(encoding='utf-8'))
        if fixture.get('reference_sha256') != fingerprint:
            raise SystemExit('MintServer reference source/assets changed; review and regenerate differential vectors')
        print(f'MintServer reference fingerprint matches: {fingerprint}')
        return
    directory = Path(tempfile.mkdtemp(prefix='mintserver-mintserver-rust-'))
    shutil.copytree(reference / 'lib', directory / 'lib')
    shutil.copytree(reference / 'servers/game-server', directory / 'servers/game-server')
    # Carry the reference's cargo source replacement (e.g. the rsproxy mirror);
    # offline resolution against the default crates.io index fails otherwise.
    if (reference / '.cargo').is_dir():
        shutil.copytree(reference / '.cargo', directory / '.cargo')
    for name in ('Cargo.toml', 'Cargo.lock'):
        shutil.copy2(reference / name, directory / name)
    manifest = directory / 'servers/game-server/Cargo.toml'
    manifest.write_text(manifest.read_text() + '\n[dev-dependencies]\nserde_json.workspace = true\n')
    source = directory / 'servers/game-server/src/main.rs'
    source.write_text(source.read_text() + '\n' + (ROOT / 'tools/mintserver_reference_vectors.rs').read_text(encoding='utf-8'), encoding='utf-8')
    sender = directory / 'servers/game-server/src/net/udp_server.rs'
    sender.write_text(sender.read_text() + '\npub fn differential_sender(id: SessionID) -> PacketSender {\n'
                      '    let (tx, _rx) = mpsc::channel(256); PacketSender(id, tx)\n}\n')
    net = directory / 'servers/game-server/src/net/mod.rs'
    net.write_text(net.read_text() + '\npub use udp_server::differential_sender;\n')
    args.output.parent.mkdir(parents=True, exist_ok=True)
    environment = dict(os.environ, MINTSERVER_REFERENCE=str(reference), MINTSERVER_VECTOR_OUTPUT=str(args.output.resolve()),
                       CARGO_TARGET_DIR=str(ROOT / '.local/fadia-reference-target'))
    result = subprocess.run(['cargo', 'test', '--manifest-path', str(directory / 'Cargo.toml'), '-p',
                             'fadia-game-server', '--offline', 'differential::export_vectors', '--', '--exact'],
                            cwd=directory, env=environment, timeout=1800)
    if result.returncode:
        raise SystemExit(result.returncode)
    fixture = json.loads(args.output.read_text(encoding='utf-8'))
    fixture['reference_sha256'] = fingerprint
    args.output.write_text(json.dumps(fixture, ensure_ascii=False, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(f'Rust-generated vectors: {args.output}; isolated sources: {directory}', flush=True)


if __name__ == '__main__':
    main()
