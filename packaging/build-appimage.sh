#!/bin/sh
# Baut NetRadio-x64.AppImage aus dem linux-x64-Build.
#
# Vorher unter Windows (im Projektordner):
#   dotnet publish NetRadioLinux.csproj -c Release -r linux-x64 --self-contained -o bin/publish/linux-x64
# Dann in WSL oder unter Linux (braucht mksquashfs aus dem Paket squashfs-tools):
#   sh packaging/build-appimage.sh
# Ergebnis: bin/appimage/NetRadio-x64.AppImage (ohne Versionsnummer, damit der Download-Link gleich bleibt)
#
# Ein AppImage ist der Startteil („runtime“) mit einem angehängten SquashFS-Abbild des Programmordners. Der Startteil steht nicht
# im Repository; er muss als lib/appimage/runtime-x86_64 vorliegen:
#   https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64
set -eu

runtime_sha256=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d

project=$(cd "$(dirname "$0")/.." && pwd)
publish="$project/bin/publish/linux-x64"
runtime="$project/lib/appimage/runtime-x86_64"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project/NetRadioLinux.csproj")
output="$project/bin/appimage/NetRadio-x64.AppImage"

[ -f "$publish/NetRadioLinux" ] || { echo "Kein Build in $publish – zuerst dotnet publish ausführen." >&2; exit 1; }
for lib in libbass.so libbass_aac.so libbassflac.so libbassopus.so libbasshls.so; do
    [ -f "$publish/$lib" ] || { echo "$lib fehlt in $publish." >&2; exit 1; }
done
[ -f "$runtime" ] || { echo "$runtime fehlt – Adresse siehe oben in diesem Skript." >&2; exit 1; }
echo "$runtime_sha256  $runtime" | sha256sum -c --quiet - || { echo "$runtime hat nicht die erwartete Prüfsumme." >&2; exit 1; }

# Im Linux-Dateisystem zusammenstellen: Unter /mnt/… (Windows-Laufwerke) stimmen die Dateirechte nicht.
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
appdir="$stage/AppDir"

mkdir -p "$appdir/usr/lib/netradio" "$appdir/usr/bin" "$appdir/usr/share/applications" \
         "$appdir/usr/share/icons/hicolor/256x256/apps" "$appdir/usr/share/doc/netradio"
cp -r "$publish/." "$appdir/usr/lib/netradio/"
find "$appdir" -type d -exec chmod 755 {} +
find "$appdir" -type f -exec chmod 644 {} +
chmod 755 "$appdir/usr/lib/netradio/NetRadioLinux"
[ -f "$appdir/usr/lib/netradio/createdump" ] && chmod 755 "$appdir/usr/lib/netradio/createdump"
ln -s ../lib/netradio/NetRadioLinux "$appdir/usr/bin/netradio"

cat > "$appdir/AppRun" <<'EOF'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
exec "$here/usr/lib/netradio/NetRadioLinux" "$@"
EOF
chmod 755 "$appdir/AppRun"

install -m 644 "$project/packaging/netradio.desktop" "$appdir/usr/share/applications/netradio.desktop"
echo "X-AppImage-Version=$version" >> "$appdir/usr/share/applications/netradio.desktop"
install -m 644 "$project/packaging/netradio.png" "$appdir/usr/share/icons/hicolor/256x256/apps/netradio.png"
sed 's:opt/netradio/:usr/lib/netradio/:g' "$project/packaging/copyright" > "$appdir/usr/share/doc/netradio/copyright"
# Im Stammordner erwarten Dateimanager und AppImage-Helfer den Desktop-Eintrag und das Symbol
ln -s usr/share/applications/netradio.desktop "$appdir/netradio.desktop"
ln -s usr/share/icons/hicolor/256x256/apps/netradio.png "$appdir/netradio.png"
ln -s netradio.png "$appdir/.DirIcon"

mksquashfs "$appdir" "$stage/app.squashfs" -root-owned -noappend -no-xattrs -comp zstd -Xcompression-level 19 -quiet -no-progress
mkdir -p "$project/bin/appimage"
cat "$runtime" "$stage/app.squashfs" > "$output"
chmod 755 "$output"
echo "$output"
