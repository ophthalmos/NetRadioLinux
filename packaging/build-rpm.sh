#!/bin/sh
# Baut das RPM-Paket netradio-<Version>-1.x86_64.rpm (Fedora, openSUSE) aus dem linux-x64-Build.
#
# Vorher unter Windows (im Projektordner):
#   dotnet publish NetRadioLinux.csproj -c Release -r linux-x64 --self-contained -o bin/publish/linux-x64
# Dann in WSL oder unter Linux (braucht rpmbuild; Ubuntu: Paket rpm, Fedora: Paket rpm-build):
#   sh packaging/build-rpm.sh
# Ergebnis: bin/rpm/netradio-<Version>-1.x86_64.rpm
set -eu

project=$(cd "$(dirname "$0")/.." && pwd)
publish="$project/bin/publish/linux-x64"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project/NetRadioLinux.csproj")
package="netradio-${version}-1.x86_64.rpm"

command -v rpmbuild >/dev/null || { echo "rpmbuild fehlt – unter Ubuntu: sudo apt install rpm" >&2; exit 1; }
[ -f "$publish/NetRadioLinux" ] || { echo "Kein Build in $publish – zuerst dotnet publish ausführen." >&2; exit 1; }
for lib in libbass.so libbass_aac.so libbassflac.so libbassopus.so libbasshls.so; do
    [ -f "$publish/$lib" ] || { echo "$lib fehlt in $publish." >&2; exit 1; }
done

# Im Linux-Dateisystem zusammenstellen: Unter /mnt/… (Windows-Laufwerke) stimmen die Dateirechte nicht.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
stage="$work/stage"

mkdir -p "$stage/opt/netradio" "$stage/usr/bin" "$stage/usr/share/applications" \
         "$stage/usr/share/icons/hicolor/256x256/apps" "$stage/usr/share/doc/netradio"
cp -r "$publish/." "$stage/opt/netradio/"
find "$stage" -type d -exec chmod 755 {} +
find "$stage" -type f -exec chmod 644 {} +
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

# Abhängigkeiten als Bibliotheksdateien statt Paketnamen: Die Pakete heißen bei Fedora und openSUSE verschieden.
# Die fertigen Programmdateien bleiben unverändert (kein strip, keine Debug-Pakete, keine automatische Abhängigkeitssuche).
cat > "$work/netradio.spec" <<EOF
%global debug_package %{nil}
%global __os_install_post %{nil}
%global _build_id_links none
%global _buildhost localhost
%global _rpmformat 4
%global _binary_payload w19.zstdio

Name: netradio
Version: $version
Release: 1
Summary: Internet radio player
License: GPL-3.0-or-later AND MIT AND OFL-1.1 AND LicenseRef-BASS
URL: https://www.netradio.info
Vendor: Wilhelm Happe
Packager: Wilhelm Happe <12194023+ophthalmos@users.noreply.github.com>
AutoReqProv: no
Requires: /bin/sh
Requires: libc.so.6(GLIBC_2.27)(64bit)
Requires: libstdc++.so.6()(64bit)
Requires: libfontconfig.so.1()(64bit)
Requires: libX11.so.6()(64bit)
Requires: libXext.so.6()(64bit)
Requires: libXi.so.6()(64bit)
Requires: libXrandr.so.2()(64bit)
Requires: libXcursor.so.1()(64bit)
Requires: libXfixes.so.3()(64bit)
Requires: libICE.so.6()(64bit)
Requires: libSM.so.6()(64bit)
Requires: libasound.so.2()(64bit)
Requires: libssl.so.3()(64bit)
Recommends: (pipewire-alsa if pipewire)

%description
NetRadio plays internet radio stations (MP3, AAC/AAC+, Ogg, Opus, FLAC
and HLS) and shows the current song title. It keeps up to 25 favourite
stations on buttons, logs the song history and searches new stations
in the radio-browser.info directory.

%install
mkdir -p "%{buildroot}"
cp -a "$stage/." "%{buildroot}/"

%files
%defattr(-,root,root,-)
/opt/netradio
/usr/bin/netradio
/usr/share/applications/netradio.desktop
/usr/share/icons/hicolor/256x256/apps/netradio.png
%dir /usr/share/doc/netradio
/usr/share/doc/netradio/copyright
EOF

rpmbuild -bb --quiet --target x86_64 --define "_topdir $work/rpmbuild" --define "_rpmdir $work/out" "$work/netradio.spec" >&2
mkdir -p "$project/bin/rpm"
cp "$work/out/x86_64/$package" "$project/bin/rpm/$package"
echo "$project/bin/rpm/$package"
