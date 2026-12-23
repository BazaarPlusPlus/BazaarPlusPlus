#!/bin/bash
# Forced command. Only the operator supplies the root; never execute client input.
set -euo pipefail
export LC_ALL=C
umask 022

die() { echo "mirror: $*" >&2; exit 1; }

[[ $# == 1 && $1 == /* && -d $1 ]] || die 'invalid mirror root'
root=$1
command=${SSH_ORIGINAL_COMMAND-}
IFS=' ' read -r version build file url size sha <<< "$command"
[[ $command == "$version $build $file $url $size $sha" ]] || die 'expected six space-separated arguments'
[[ $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || die 'invalid version'
[[ $build =~ ^[a-f0-9]{12}$ ]] || die 'invalid build ID'
[[ $file =~ ^[A-Za-z0-9][A-Za-z0-9_.-]*$ && $file != *..* ]] || die 'invalid file name'
[[ $size =~ ^[1-9][0-9]*$ ]] || die 'invalid byte count'
[[ $sha =~ ^[a-f0-9]{64}$ ]] || die 'invalid SHA-256'
prefix=https://cdn.bazaarplusplus.com/installer/candidates/$version/$build
case $url in
    "$prefix/windows-x86_64/installer/$file" | "$prefix/darwin-aarch64/installer/$file" | "$prefix/android-aarch64/app/$file") ;;
    *) die 'invalid candidate URL' ;;
esac

dir=$root/$version/$build
dest=$dir/$file
[[ ! -L $root/$version && ! -L $dir ]] || die 'unexpected directory symlink'
mkdir -p -- "$dir"

verify() {
    local actual
    [[ -f $1 && ! -L $1 ]] || die "expected a regular file at $1"
    actual=$(stat -c%s -- "$1")
    [[ $actual == "$size" ]] || die "size mismatch at $1: got $actual, expected $size"
    actual=$(sha256sum -- "$1")
    [[ ${actual%% *} == "$sha" ]] || die "SHA-256 mismatch at $1"
}

if [[ -e $dest || -L $dest ]]; then
    verify "$dest"
    exit 0
fi

# Remember signals until the background PID is available.
cancelled=0
trap 'cancelled=1' HUP INT TERM
tmp=$(mktemp "$dir/.pull.XXXXXXXXXX")
trap 'rm -f -- "$tmp"' EXIT
cancel_download() {
    trap '' HUP INT TERM
    kill "$downloader" 2>/dev/null || true
    # A late open by curl must finish before EXIT unlinks the output.
    wait "$downloader" || true
    exit 1
}
# The CDN serves objects directly. Never follow a redirect outside the allowlist.
curl --disable --fail --silent --show-error --location --max-redirs 0 \
    --retry 3 --retry-delay 2 --retry-max-time 600 --connect-timeout 30 --max-time 600 \
    --max-filesize "$size" --output "$tmp" "$url" &
# Bash delays traps for foreground commands. Interrupt wait and stop curl promptly.
downloader=$!
trap cancel_download HUP INT TERM
if (( cancelled )); then cancel_download; fi
wait "$downloader"
trap 'exit 1' HUP INT TERM
verify "$tmp"
chmod 0644 "$tmp"
# link(2) cannot replace another pull's file. Check the winner if we lost.
if ! ln -- "$tmp" "$dest" 2>/dev/null; then
    [[ -e $dest ]] || die "cannot publish $dest"
    verify "$dest"
fi
