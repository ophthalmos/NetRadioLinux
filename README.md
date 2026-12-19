# NetRadio for Linux

NetRadio for Linux is a compact, free internet radio player that keeps your 25 favorite stations one click away. It is the Linux edition of [NetRadio](https://github.com/ophthalmos/NetRadio) for Windows, built with [Avalonia UI](https://avaloniaui.net) and .NET 10.

- Plays MP3, AAC/AAC+, Ogg, Opus, FLAC and HLS streams
- Finds new stations in the [radio-browser.info](https://www.radio-browser.info) directory
- Records MP3 and AAC streams unchanged
- Shows the current song title and keeps a song history
- Includes a spectrum display and a mini player

## Installation

Both downloads (64-bit) are available at [www.netradio.info/app](https://www.netradio.info/app/#linux).

**Debian package** – recommended for Ubuntu, Linux Mint, Debian and related distributions:

```sh
sudo apt install ./netradio_amd64.deb
```

**AppImage** – for other distributions such as Fedora, openSUSE or Arch. No installation required; make the file executable and run it:

```sh
chmod +x NetRadio-x64.AppImage
./NetRadio-x64.AppImage
```

## Building

1. Clone this repository and [NetRadio](https://github.com/ophthalmos/NetRadio) side by side into the same folder; some source files and icons are shared.
2. Download the Linux versions of BASS, BASS_AAC, BASSFLAC, BASSHLS and BASSOPUS from [un4seen.com](https://www.un4seen.com) and copy the x86_64 `.so` files to `lib/linux-x64`.
3. Run the following commands with the .NET 10 SDK:

```sh
dotnet publish NetRadioLinux.csproj -c Release -r linux-x64 --self-contained -o bin/publish/linux-x64
sh packaging/build-deb.sh
```

To build the AppImage, install `squashfs-tools`, save [runtime-x86_64](https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64) to `lib/appimage` and run `sh packaging/build-appimage.sh`.

## License

NetRadio is licensed under the GNU General Public License, version 3 or later. The BASS audio library is not open source; it is free for non-commercial use and not part of this repository.
