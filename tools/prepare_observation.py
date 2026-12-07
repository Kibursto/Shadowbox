#!/usr/bin/env python3
"""Prepare an isolated, local Forge server workspace for observing a saved world."""
import argparse
import json
from pathlib import Path
import shutil


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("world", type=Path)
    parser.add_argument("directory", type=Path, help="new server directory")
    parser.add_argument("--corners", type=int, nargs=8, required=True, metavar="COORD")
    parser.add_argument("--height", type=int, nargs=2, default=(-64, 319), metavar=("MIN", "MAX"))
    parser.add_argument("--dimension", choices=("overworld", "the_nether", "the_end"), default="overworld")
    parser.add_argument("--interval-ticks", type=int, default=20)
    parser.add_argument("--port", type=int, default=25597)
    args = parser.parse_args()
    world = args.world.resolve(strict=True)
    target = args.directory.resolve()
    if not (world / "level.dat").is_file():
        parser.error("world must contain level.dat")
    if target.exists() or target.is_relative_to(world):
        parser.error("choose a new server directory outside the source world")
    if any(path.is_symlink() or getattr(path, "is_junction", lambda: False)() for path in world.rglob("*")):
        parser.error("the source world contains a link or junction")
    points = list(zip(args.corners[::2], args.corners[1::2]))
    xs, zs = zip(*points)
    height = args.height
    if len(set(points)) != 4 or any(abs(c) > 30_000_000 for c in args.corners):
        parser.error("provide four distinct corners in perimeter order")
    if (max(xs)//16 - min(xs)//16 + 1) * (max(zs)//16 - min(zs)//16 + 1) > 1024:
        parser.error("the selection bounding box exceeds 1024 chunks")
    if not -2048 <= height[0] <= height[1] <= 2047:
        parser.error("invalid height interval")
    if not 5 <= args.interval_ticks <= 1200 or not 1024 <= args.port <= 65535:
        parser.error("invalid sampling interval or port")

    copy = target / "world"
    def ignored(folder, names):
        return {"session.lock"} & set(names) if Path(folder) == world else set()
    shutil.copytree(world, copy, ignore=ignored)
    (copy / "shadowbox-observe.json").write_text(json.dumps({
        "dimension": "minecraft:" + args.dimension,
        "corners": [{"x": x, "z": z} for x, z in points],
        "minY": height[0], "maxY": height[1], "intervalTicks": args.interval_ticks,
    }, indent=2) + "\n", encoding="utf-8")
    (target / "server.properties").write_text(
        f"level-name=world\nserver-ip=127.0.0.1\nserver-port={args.port}\n"
        "pause-when-empty-seconds=-1\nview-distance=2\nsimulation-distance=3\nenable-rcon=false\n",
        encoding="utf-8",
    )
    (copy / ".shadowbox-simulation-copy").touch()
    print(target)


if __name__ == "__main__":
    main()
