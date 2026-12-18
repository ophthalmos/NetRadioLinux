#!/bin/sh
# Baut das Debian-Paket netradio_<Version>_amd64.deb aus dem linux-x64-Build.
#
# Vorher unter Windows (im Projektordner):
#   dotnet publish NetRadioLinux.csproj -c Release -r linux-x64 --self-contained -o bin/publish/linux-x64
# Dann in WSL oder unter Linux:
#   sh packaging/build-deb.sh
# Ergebnis: bin/deb/netradio_<Version>_amd64.deb
#
# Die BASS-Bibliotheken (lib/linux-x64/*.so) stehen nicht im Repository; sie müssen vor dem Publish dort liegen.
set -eu

project=$(cd "$(dirname "$0")/.." && pwd)
publish="$project/bin/publish/linux-x64"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project/NetRadioLinux.csproj")
package="netradio_${version}_amd64.deb"

[ -x "$publish/NetRadioLinux" ] || [ -f "$publish/NetRadioLinux" ] || { echo "Kein Build in $publish – zuerst dotnet publish ausführen." >&2; exit 1; }
for lib in libbass.so libbass_aac.so libbassflac.so libbassopus.so libbasshls.so; do
    [ -f "$publish/$lib" ] || { echo "$lib fehlt in $publish." >&2; exit 1; }
done

# Im Linux-Dateisystem zusammenstellen: Unter /mnt/… (Windows-Laufwerke) stimmen die Dateirechte nicht.
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
chmod 755 "$stage" # mktemp legt 700 an; das würde zum Wurzelverzeichnis des Pakets

mkdir -p "$stage/DEBIAN" "$stage/opt/netradio" "$stage/usr/bin" "$stage/usr/share/applications" \
         "$stage/usr/share/icons/hicolor/256x256/apps" "$stage/usr/share/doc/netradio"
cp -r "$publish/." "$stage/opt/netradio/"
find "$stage/opt/netradio" -type d -exec chmod 755 {} +
find "$stage/opt/netradio" -type f -exec chmod 644 {} +
chmod 755 "$stage/opt/netradio/NetRadioLinux"
[ -f "$stage/opt/netradio/createdump" ] && chmod 755 "$stage/opt/netradio/createdump"

cat > "$stage/usr/bin/netradio" <<'EOF'
#!/bin/sh
exec /opt/netradio/NetRadioLinux "$@"
EOF
chmod 755 "$stage/usr/bin/netradio"

install -m 644 "$project/packaging/netradio.desktop" "$stage/usr/share/applications/netradio.desktop"
install -m 644 "$project/packaging/netradio.png" "$stage/usr/share/icons/hicolor/256x256/apps/netradio.png"
install -m 644 "$project/packaging/copyright" "$stage/usr/share/doc/netradio/copyright"

size=$(du -sk --exclude=DEBIAN "$stage" | cut -f1)
cat > "$stage/DEBIAN/control" <<EOF
Package: netradio
Version: $version
Section: sound
Priority: optional
Architecture: amd64
Installed-Size: $size
Depends: libc6 (>= 2.31), libfontconfig1, libx11-6, libice6, libsm6, libasound2t64 | libasound2, libssl3t64 | libssl3
Maintainer: Wilhelm Happe <12194023+ophthalmos@users.noreply.github.com>
Homepage: https://www.netradio.info
Description: Internet radio player
 NetRadio plays internet radio stations (MP3, AAC/AAC+, Ogg, Opus, FLAC
 and HLS) and shows the current song title. It keeps up to 25 favourite
 stations on buttons, logs the song history and searches new stations
 in the radio-browser.info directory.
EOF

mkdir -p "$project/bin/deb"
dpkg-deb --build --root-owner-group -Zxz "$stage" "$project/bin/deb/$package" >/dev/null
echo "$project/bin/deb/$package"
