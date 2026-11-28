"""Materialize the native port revision that the 0.7.0 receipts describe."""
from pathlib import Path
import subprocess
import sys


def historical_port_root(repository: Path) -> Path:
    """Read old implementation and test hashes from the port revision that earned them."""
    revision = "9942b3c38e6b16a9c9b95641979d38c1d72829d4"
    target = repository / "temp" / "tests" / "port-archive"
    if not (target / ".git").is_dir():
        target.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(
            ["git", "clone", "--no-checkout", "--config", "core.autocrlf=false",
             str(repository), str(target)], check=True,
        )
    if subprocess.run(["git", "-C", str(target), "cat-file", "-e", revision], capture_output=True).returncode:
        subprocess.run(["git", "-C", str(target), "fetch", "--depth=1",
                        "https://github.com/Gonie-Gonie/EPlusSimple-Grasshopper.git", revision], check=True)
    if not (target / "scripts/reference.ps1").is_file():
        subprocess.run(["git", "-C", str(target), "checkout", "--detach", revision], check=True)
    actual = subprocess.check_output(["git", "-C", str(target), "rev-parse", "HEAD"], text=True).strip()
    if actual != revision:
        raise ValueError(f"Historical port checkout must be at {revision}: {target}")
    if subprocess.check_output(["git", "-C", str(target), "status", "--porcelain"], text=True).strip():
        raise RuntimeError(f"Historical port checkout has edits: {target}")
    return target


if __name__ == "__main__":
    print(historical_port_root(Path(sys.argv[1]).resolve()))
