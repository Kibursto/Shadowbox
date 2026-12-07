"""Integration tests using independently encoded Java NBT fixtures; requires .NET 8."""
import gzip
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
DOTNET = os.environ.get("DOTNET", "dotnet")
subprocess.run([DOTNET, "build", str(ROOT / "src/Shadowbox.Cli"), "--nologo"], check=True)
DLL = ROOT / "src/Shadowbox.Cli/bin/Debug/net8.0/shadowbox.dll"

def string(value):
    data = value.encode("utf-8")
    return struct.pack(">H", len(data)) + data

def tag(kind, name, value):
    return bytes([kind]) + string(name) + value

def run(world, *args):
    return subprocess.run([DOTNET, str(DLL), str(world), *args],
                          text=True, capture_output=True)

def hashes(world):
    return {str(p.relative_to(world)): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in world.rglob("*") if p.is_file()}

with tempfile.TemporaryDirectory() as temp:
    world = Path(temp)
    data = tag(8, "LevelName", string("Shadowbox測試"))
    data += tag(10, "Version", tag(8, "Name", string("fixture")) + b"\0")
    data += tag(3, "DataVersion", struct.pack(">i", 3955))
    data += tag(4, "Time", struct.pack(">q", 48000))
    data += tag(4, "DayTime", struct.pack(">q", -6000))
    data += tag(4, "LastPlayed", struct.pack(">q", 0))
    data += tag(1, "raining", b"\1") + tag(1, "thundering", b"\0")
    payload = tag(10, "", tag(10, "Data", data + b"\0") + b"\0")
    (world / "level.dat").write_bytes(gzip.compress(payload))
    (world / "DIM-1/region").mkdir(parents=True)
    (world / "DIM-1/region/r.0.0.mca").write_bytes(b"fixture")
    (world / "loop").symlink_to(world, target_is_directory=True)
    before = hashes(world)
    result = run(world, "--json")
    assert result.returncode == 0, result.stderr
    report = json.loads(result.stdout)
    assert report["schemaVersion"] == 2
    metadata = report["metadata"]
    assert metadata["name"] == "Shadowbox測試"
    assert metadata["dayTime"] == -6000
    assert metadata["time"] == 48000 and metadata["dataVersion"] == 3955
    assert metadata["raining"] is True and metadata["thundering"] is False
    assert metadata["lastPlayed"].startswith("1970-01-01")
    assert any(f["category"] == "terrain" for f in report["files"])
    assert any("略過連結" in w for w in report["warnings"])
    assert before == hashes(world), "Source world changed"
    assert "Shadowbox測試" in run(world).stdout
    minimal = tag(10, "", tag(10, "Data", b"\0") + b"\0")
    (world / "level.dat").write_bytes(gzip.compress(minimal))
    assert json.loads(run(world, "--json").stdout)["metadata"]["name"] is None
    for broken in [b"bad NBT", gzip.compress(payload[:-4]),
                   gzip.compress(tag(10, "", b"\0"))]:
        (world / "level.dat").write_bytes(broken)
        result = run(world, "--json")
        assert result.returncode == 0, result.stderr
        report = json.loads(result.stdout)
        assert report["metadata"] is None
        assert any("無法解析" in w for w in report["warnings"])
    (world / "level.dat").unlink()
    assert run(world).returncode == 2
    assert run(world, "--invalid").returncode == 1
print("PASS: metadata, missing fields, corruption, categories, links, read-only and CLI errors")
