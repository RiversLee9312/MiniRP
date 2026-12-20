#!/bin/sh
set -eu
# Keep the upstream source and Cargo output out of the product source tree.
root=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
work=${MINIRP_LAYERFS_BUILD:?set MINIRP_LAYERFS_BUILD to a private local build directory}
mkdir -p "$work"
work=$(CDPATH='' cd -- "$work" && pwd)
revision=1a8d46c24de70d217fa95e510c85beb2575ecfc6
sha=29adedf55c10bd3eaafe5455d0b690d0c563346c4f95a5f50fd6bcbd1b87ff8a
archive=${MINIRP_LAYERFS_SOURCE:-"$work/layerfs-$revision.tar.gz"}
if [ ! -f "$archive" ]; then
  curl --fail --location --output "$archive.tmp" "https://codeload.github.com/Ephemeral-AI-Lab/layerfs/tar.gz/$revision"
  mv "$archive.tmp" "$archive"
fi
actual=$(python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$archive")
[ "$actual" = "$sha" ] || { echo 'LayerFS source checksum mismatch' >&2; exit 1; }
if [ ! -d "$work/upstream" ]; then
  mkdir "$work/upstream"
  tar -xzf "$archive" --strip-components=1 -C "$work/upstream"
fi
crate="$work/upstream/api/crates/minirp-layerfs"
mkdir -p "$crate/src"
cp "$root/Cargo.toml" "$crate/Cargo.toml"
cp "$root/src/"*.rs "$crate/src/"
cp "$root/Cargo.lock" "$work/upstream/Cargo.lock"
python3 "$root/prepare-upstream.py" "$work/upstream"
cd "$work/upstream"
# Remap diagnostics from the source and Cargo cache for redistributable builds.
# CARGO_ENCODED_RUSTFLAGS, when supplied for a cross linker, takes precedence;
# use those same two prefix mappings in that explicit argument list.
if [ -z "${CARGO_ENCODED_RUSTFLAGS:-}" ]; then
    export RUSTFLAGS="${RUSTFLAGS:-} --remap-path-prefix=$work/upstream=/_/LayerFS --remap-path-prefix=${CARGO_HOME:-$HOME/.cargo}=/_/Cargo"
fi
export CARGO_PROFILE_RELEASE_DEBUG=0
export CARGO_PROFILE_RELEASE_STRIP=symbols
exec cargo "+${MINIRP_LAYERFS_RUST_TOOLCHAIN:-nightly-2026-11-03}" build --locked -p minirp-layerfs --release -j "${MINIRP_BUILD_JOBS:-2}" "$@"
