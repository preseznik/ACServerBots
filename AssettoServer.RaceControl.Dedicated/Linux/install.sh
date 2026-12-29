#!/usr/bin/env bash
# Install a trusted Race Control archive on a new host, or replace its binaries while stopped.
set -euo pipefail
umask 077
die() { echo "race-control: $*" >&2; exit 1; }
[[ $EUID == 0 ]] || die "Run as root."
[[ $(uname -m) == x86_64 && -d /run/systemd/system ]] || die "Requires x86-64 Linux running systemd."
[[ $(systemctl --version | awk 'NR==1 {print $2}') -ge 247 ]] || die "Requires systemd 247 or later."
base=/opt/race-control
state=/var/lib/race-control
config=/etc/race-control
unit=/etc/systemd/system/race-control.service
src=$(cd -- "$(dirname -- "$0")" && pwd -P)
exec 9>/run/race-control-install.lock
flock -n 9 || die "Another installer is running."
generate_key() {
    local key
    key=$(mktemp "$config/.admin-key.XXXXXXXX")
    od -An -N32 -tx1 /dev/urandom | tr -d ' \n' > "$key"
    echo >> "$key"
    mv -T "$key" "$config/admin-key"
}
if [[ $# == 1 && ( $1 == --show-admin-key || $1 == --regenerate-admin-key ) ]]; then
    [[ -f $base/.installed && -f $config/admin-key ]] || die "No managed admin key."
    if [[ $1 == --show-admin-key ]]; then
        cat "$config/admin-key"
    else
        case $(systemctl show -p ActiveState --value race-control.service) in
            inactive|failed) ;;
            *) die "Stop race-control.service before replacing its key." ;;
        esac
        generate_key
        echo "Replaced admin key. Use --show-admin-key to view it privately."
    fi
    exit 0
fi
(cd "$src" && sha256sum --strict --quiet -c SHA256SUMS)
[[ -x $src/host/RaceControl.Dedicated && -x $src/server/AssettoServer ]] || die "Extract with tar on Linux to preserve executables."

wizard=false
if [[ $# == 0 || ( $# == 1 && $1 == --setup ) ]]; then
    wizard=true
    read -r -p "Racing preset JSON path > " preset
    read -r -p "Private Assetto Corsa folder (contains content) > " ac
    [[ -n $preset && -n $ac ]] || die "Both paths are required."
    set -- "$preset" "$ac"
fi

if [[ $# == 1 && $1 == --upgrade ]]; then
    [[ -f $base/.installed && -L $base/current && -f $unit ]] || die "No managed installation."
    case $(systemctl show -p ActiveState --value race-control.service) in
        inactive|failed) ;;
        *) die "Stop race-control.service before upgrading." ;;
    esac
elif [[ $# == 2 ]]; then
    preset=$1
    content=$2/content
    [[ -s $preset && -f $preset ]] || die "Provide a racing event JSON file."
    for kind in cars tracks weather; do
        [[ -d $content/$kind ]] || die "Missing $content/$kind"
    done
    special=$(find "$content/cars" "$content/tracks" "$content/weather" ! -type f ! -type d -print -quit)
    [[ -z $special ]] || die "Use real files and directories in the content copy."
    for path in "$base" "$config" "$state" "$unit" "$unit.d"; do
        [[ ! -e $path && ! -L $path ]] || die "$path already exists. Use --upgrade for a managed installation."
    done
    if getent passwd race-control >/dev/null || getent group race-control >/dev/null; then
        die "The race-control account or group already exists."
    fi

    # Finish the large copy in a private directory before creating the account.
    tmp=$(mktemp -d /var/lib/.race-control.XXXXXXXX)
    if $wizard; then
        mkdir "$tmp/config"
        "$src/host/RaceControl.Dedicated" --setup-service "$tmp/config" "$preset"
    fi
    echo "Copying cars, tracks and weather to $tmp/ac/content"
    mkdir -p "$tmp/ac/content"
    cp -R --reflink=auto --no-preserve=mode,ownership -- "$content/cars" "$content/tracks" "$content/weather" "$tmp/ac/content/"
    if [[ -f $2/system/data/surfaces.ini ]]; then
        install -D -m 0600 -- "$2/system/data/surfaces.ini" "$tmp/ac/system/data/surfaces.ini"
    fi
    if $wizard; then
        mv -T "$tmp/config" "$config"
        if [[ -f $config/web.pfx ]]; then
            install -d -m 0755 "$unit.d"
            printf '%s\n' '[Service]' 'LoadCredential=web.pfx:/etc/race-control/web.pfx' \
                'Environment=ASRC_WEB_CERTIFICATE=%d/web.pfx' > "$unit.d/lan.conf"
            echo "Public certificate: /etc/race-control/web.cer"
        fi
    else
        install -d -m 0700 "$config"
        printf 'ASRC_WEB_PORT=8772\n' > "$config/host.env"
    fi
    useradd --system --user-group --no-create-home --home-dir "$state" --shell /usr/sbin/nologin race-control
    chown -R --no-dereference race-control:race-control "$tmp"
    mv -T "$tmp" "$state"
    install -m 0600 -- "$preset" "$config/event.json"
    generate_key
    install -d -m 0755 "$base"
else
    die "Usage: $0 --setup | PRESET.json AC_ROOT | --upgrade | --show-admin-key | --regenerate-admin-key"
fi

# Switch only after validating the new tree. Keep the previous version for recovery.
release=$(mktemp -d "$base/build.XXXXXXXX")
cp -R -- "$src"/{host,server,LICENSE,THIRD_PARTY_NOTICES.md,README.md,race-control.service,install.sh,SHA256SUMS,update.py,race-control-update.service,race-control-update.timer} "$release/"
(cd "$release" && sha256sum --strict --quiet -c SHA256SUMS)
chmod -R u=rwX,go=rX "$release"
if [[ -L $base/current ]]; then
    ln -s "$(readlink -f "$base/current")" "$release.previous"
    mv -Tf "$release.previous" "$base/previous"
fi
# Keep the updater available when rolling back to a build without it. Scheduling is opt-in.
install -m 0755 "$release/update.py" "$base/update.py"
install -m 0644 "$release"/race-control-update.{service,timer} /etc/systemd/system/
ln -s "$release" "$release.link"
mv -Tf "$release.link" "$base/current"
install -m 0644 "$release/race-control.service" "$unit"
touch "$base/.installed"
systemctl daemon-reload
echo "Installed $release. Check /etc/race-control/host.env, then run systemctl enable --now race-control.service."
echo "Read the local login key with sudo /opt/race-control/current/install.sh --show-admin-key"
