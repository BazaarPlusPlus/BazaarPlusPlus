#!/bin/bash
# Run as root on the Linux mirror host from a reviewed copy of this directory.
set -euo pipefail
umask 077
die() { echo "install: $*" >&2; exit 1; }

[[ $EUID == 0 ]] || die 'run as root'
for tool in curl sha256sum stat sshd ssh-keygen getent runuser systemctl; do
    command -v "$tool" >/dev/null || die "missing prerequisite: $tool"
done
cd "$(dirname "$0")"
bash -n bpp-mirror-pull.sh
user=bpp-mirror
root=/srv/bpp-mirror/bazaarplusplus
pull=/usr/local/bin/bpp-mirror-pull
conf=/etc/ssh/sshd_config.d/bpp-mirror.conf
home=$(getent passwd "$user" | cut -d: -f6)
keys=$home/.ssh/authorized_keys
as_mirror() { runuser -u "$user" -- "$@"; }

as_mirror test -w "$root" || die "check $root and its permissions"
as_mirror test -f "$keys" || die "check $keys"
as_mirror test ! -L "$keys" || die "unexpected symlink at $keys"
service=ssh
if ! systemctl is-active --quiet ssh; then
    service=sshd
    systemctl is-active --quiet sshd || die 'no active ssh or sshd service'
fi
backup=$(mktemp -d /root/bpp-mirror.XXXXXXXX)
echo "Backup: $backup"
as_mirror cat "$keys" > "$backup/authorized_keys"
# Preserve all other keys, restrictions and comments. Refuse an unknown layout.
awk -v forced="command=\"$pull $root\"" '
    /^(restrict,)?command="(\/usr\/bin\/|\/usr\/local\/bin\/)?rrsync -wo -no-del -no-overwrite \/srv\/bpp-mirror\/bazaarplusplus\/?"(,restrict)?[ \t]/ ||
    /^(restrict,)?command="\/usr\/local\/bin\/bpp-mirror-pull \/srv\/bpp-mirror\/bazaarplusplus"(,restrict)?[ \t]/ {
        sub(/^(restrict,)?command="[^"]+"(,restrict)?/, forced ",restrict")
        count++
    }
    { print }
    END { if (count != 1) exit 1 }
' "$backup/authorized_keys" > "$backup/new_keys" || die 'expected exactly one supported mirror key; inspect authorized_keys'
ssh-keygen -l -f "$backup/new_keys" >/dev/null
install -m 0755 -o root -g root bpp-mirror-pull.sh "$pull"

if [[ -f $conf ]]; then cp -p "$conf" "$backup/bpp-mirror.conf"; fi
restore_config() {
    if [[ -f $backup/bpp-mirror.conf ]]; then
        cp -p "$backup/bpp-mirror.conf" "$conf"
    else
        rm -f "$conf"
    fi
}
trap restore_config EXIT
cat > "$conf" <<'CONFIG'
Match User bpp-mirror
    ClientAliveInterval 15
    ClientAliveCountMax 3
Match all
CONFIG
sshd -t
effective=$(sshd -T -C "user=$user,host=localhost,addr=127.0.0.1")
if ! grep -iqx 'clientaliveinterval 15' <<< "$effective" ||
    ! grep -iqx 'clientalivecountmax 3' <<< "$effective"; then
    die 'check sshd Include and Match order'
fi
systemctl reload "$service"
trap - EXIT

# Create and rename as the account owner, never write into its home as root.
# shellcheck disable=SC2016 # The inner shell expands its own arguments. Keys arrive on stdin.
as_mirror bash -eu -c '
    tmp=$(mktemp "$1.XXXXXXXX")
    cleanup() { rm -f "$tmp"; }
    trap cleanup EXIT
    cat > "$tmp"
    mv -T "$tmp" "$1"
' bash "$keys" < "$backup/new_keys"
echo "Installed $pull for $user. Keep the backup until the mirror check passes."
