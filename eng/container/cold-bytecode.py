"""List regenerable bytecode to omit from SquashFS. Run with the guest's Python."""

import ast
import importlib.util
import sys


def hot_caches():
    # Import only the guest's top-level dependencies, never its device setup or poweroff code.
    with open("/minirp-guest.py", encoding="utf-8") as script:
        for statement in ast.parse(script.read()).body:
            if isinstance(statement, ast.Import):
                for alias in statement.names:
                    __import__(alias.name)
            elif isinstance(statement, ast.ImportFrom):
                __import__(statement.module, fromlist=[alias.name for alias in statement.names])

    # Keep the bytecode used by startup and the frequently used guest tools.
    for name in ("asyncio", "sqlite3", "ssl", "zipfile", "pip", "urllib.request"):
        __import__(name)
    return {getattr(module, "__cached__", None) for module in sys.modules.values()}


def main():
    hot = hot_caches()
    from pathlib import Path

    for cache in Path("/usr/lib").glob("python*/**/__pycache__/*.pyc"):
        if str(cache) in hot or cache.is_symlink():
            continue
        try:
            source = Path(importlib.util.source_from_cache(str(cache)))
        except ValueError:
            continue
        if source.is_file() and not source.is_symlink():
            print(cache.relative_to("/"))


if __name__ == "__main__":
    main()
