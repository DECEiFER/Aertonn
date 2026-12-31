#!/usr/bin/env bash
# Builds self-contained release packages into dist/ (Aertonn Broadcast, Pro, Rec, Tempo, Online and Import in each):
#   dist/Aertonn-<version>-win-x64.zip
#   dist/Aertonn-<version>-win-x64-setup.exe   (needs NSIS: apt install nsis)
#   dist/Aertonn-<version>-linux-x64.tar.gz
#   dist/aertonn_<version>-1_amd64.deb              (needs dpkg-deb and fakeroot)
#   dist/aertonn-<version>-1.x86_64.rpm             (needs rpmbuild: apt install rpm)
#   dist/Aertonn-<version>-macos-arm64.dmg / -x64.dmg   (on a Mac; a .zip when built on Linux)
# Usage: ./build.sh [win|win-zip|linux|mac|all] [version]   (defaults: all, version from git)
# win-zip skips the Windows installer.
# Fetches the BASS libraries for each platform first if they are missing.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
PROJECT="$ROOT/src/Playout.App"
DIST="$ROOT/dist"
NAME=Aertonn # the packages' names (the in-app updater looks for these)
EXE=AertonnBroadcast

target=${1:-all}
version=${2:-$(git -C "$ROOT" describe --tags --always --dirty 2>/dev/null || echo dev)}
# The app compares this with GitHub releases to offer updates; 0.0.0 (untagged build) never offers one.
appver=$(grep -oE '^v?[0-9]+(\.[0-9]+){1,3}' <<<"$version" | tr -d v || true)
appver=${appver:-0.0.0}

command -v dotnet >/dev/null || { echo "dotnet not found. Install the .NET 10 SDK (see README)." >&2; exit 1; }

zip_contents() ( # $1 = working dir, $2 = absolute ZIP path, remaining arguments = entries
  local root=$1 archive=$2
  shift 2
  cd "$root"
  if command -v zip >/dev/null; then
    zip -qr "$archive" "$@"
  elif command -v 7z >/dev/null; then
    7z a -tzip -bd "$archive" "$@" >/dev/null
  else
    echo "Neither zip nor 7z found; cannot create the Windows package." >&2
    exit 1
  fi
)

build() { # $1 = win|linux
  local plat=$1 rid native flac out pkg archive plugin
  case $plat in
    win)   rid=win-x64;   native="$ROOT/native/win-x64";   flac=bassflac.dll ;;
    linux) rid=linux-x64; native="$ROOT/native/linux-x64"; flac=libbassflac.so ;;
    *) echo "Unknown platform: $plat (use win, linux or all)" >&2; exit 1 ;;
  esac

  # Also when an older checkout lacks an add-on added since (FLAC).
  if [[ -z "$(ls -A "$native" 2>/dev/null)" || ! -e "$native/$flac" ]]; then
    "$ROOT/scripts/fetch-bass.sh" "$plat"
  fi

  pkg="$NAME-$version-$rid"
  out="$DIST/$pkg"
  rm -rf "$out"

  echo "▶ Publishing $rid"
  # Aertonn Broadcast, Pro, Rec, Tempo, Online and the library scanner share one folder and one .NET runtime.
  for project in "$PROJECT" "$ROOT/src/Aertonn.Production" "$ROOT/src/Aertonn.Rec" "$ROOT/src/Aertonn.Tempo" "$ROOT/src/Aertonn.Online" "$ROOT/src/Aertonn.Import"; do
    # ReadyToRun: compiled ahead, so the programs open quickly (Windows most) instead of compiling as they start.
    dotnet publish "$project" -c Release -r "$rid" --self-contained -p:PublishReadyToRun=true \
      -p:DebugType=none -p:DebugSymbols=false -p:Version="$appver" -p:InformationalVersion="${version#v}" -o "$out"
  done
  # Without its compiled windows the program stops as it starts ("No precompiled XAML found"): 1.2.6 for Windows
  # went out so, from a build made while another was building the same project. Never package one.
  if ! grep -aq CompiledAvaloniaXaml "$out/AertonnBroadcast.dll"; then
    echo "✗ $out/AertonnBroadcast.dll has no compiled XAML: the programs would not start. Build again (with no other build running)." >&2
    exit 1
  fi
  if [[ "$plat" == win ]]; then
    # The separately installed D&R SDK is x86. Its optional bridge runs on the Windows .NET Framework.
    dotnet build "$ROOT/src/Aertonn.AirliteBridge" -c Release -o "$out/airlite" \
      -p:DebugType=none -p:DebugSymbols=false -p:Version="$appver" -p:InformationalVersion="${version#v}"
    [[ -s "$out/airlite/Aertonn.AirliteBridge.exe" ]] || { echo "Missing Windows Airlite bridge" >&2; exit 1; }
    for app in "$EXE" AertonnProduction AertonnRec AertonnTempo AertonnOnline AertonnImport; do
      for extension in exe dll deps.json runtimeconfig.json; do
        [[ -s "$out/$app.$extension" ]] || { echo "Missing Windows publish file: $app.$extension" >&2; exit 1; }
      done
    done
    for library in bass bassmix bassflac; do
      [[ -s "$out/$library.dll" ]] || { echo "Missing native Windows library: $library.dll" >&2; exit 1; }
    done
  fi

  cp "$ROOT/README.md" "$out/"
  cp "$ROOT"/docs/manual/Aertonn-Manual*.pdf "$out/" 2>/dev/null || echo "⚠ No user manual in docs/manual (make it with docs/manual/make-manual.sh)" >&2

  echo "▶ Packaging $pkg"
  case $plat in
    win)
      cp "$ROOT/packaging/windows/Open Aertonn Import.cmd" "$out/"
      # Elgato's installable file is a ZIP with the .sdPlugin folder at its root.
      plugin=com.aertonn.broadcast
      zip_contents "$ROOT/tools/stream-deck" "$out/.stream-deck.tmp.zip" "$plugin.sdPlugin"
      mv "$out/.stream-deck.tmp.zip" "$out/$plugin.streamDeckPlugin"
      archive="$DIST/.$pkg.tmp.zip"
      rm -f "$archive"
      zip_contents "$DIST" "$archive" "$pkg"
      mv -f "$archive" "$DIST/$pkg.zip"
      echo "→ $DIST/$pkg.zip"
      if [[ "$target" != win-zip ]]; then installer "$out" "$DIST/$pkg-setup.exe"; fi
      ;;
    linux)
      chmod +x "$out/$EXE" "$out/AertonnProduction" "$out/AertonnRec" "$out/AertonnTempo" "$out/AertonnOnline" "$out/AertonnImport"
      # Previous executable paths are still used by autostart entries and older updaters.
      ln -s "$EXE" "$out/RadioPlayout"
      ln -s "$EXE" "$out/SintonizaEmi"
      ln -s AertonnProduction "$out/SintonizaPro"
      ln -s AertonnRec "$out/SintonizaRec"
      ln -s AertonnTempo "$out/SintonizaTempo"
      ln -s AertonnOnline "$out/SintonizaOnline"
      ln -s AertonnImport "$out/radio-import"
      tar -C "$DIST" -czf "$DIST/$pkg.tar.gz" "$pkg"
      echo "→ $DIST/$pkg.tar.gz"
      deb "$out"
      rpm_package "$out"
      ;;
  esac
}

installer() { # $1 = publish dir, $2 = setup.exe path
  if ! command -v makensis >/dev/null; then
    echo "⚠ makensis not found, skipping the Windows installer (install NSIS: sudo apt install nsis)" >&2
    return
  fi
  echo "▶ Building Windows installer"
  makensis -V2 -INPUTCHARSET UTF8 -DVERSION="$version" -DSRCDIR="$1" -DOUTFILE="$2" "$ROOT/packaging/windows/installer.nsi"
  echo "→ $2"
}

# The files a Linux package installs: the app in /opt/radio-playout, commands in /usr/bin, menu entries and icons.
linux_tree() { # $1 = publish dir, $2 = root to fill
  local pkg=radio-playout root=$2
  mkdir -p "$root/opt/$pkg" "$root/usr/bin" "$root/usr/share/applications" \
    "$root/usr/share/icons/hicolor/512x512/apps"
  cp -r "$1"/. "$root/opt/$pkg/"
  ln -s "/opt/$pkg/$EXE" "$root/usr/bin/aertonn-broadcast"
  ln -s "/opt/$pkg/AertonnProduction" "$root/usr/bin/aertonn-production"
  ln -s "/opt/$pkg/AertonnRec" "$root/usr/bin/aertonn-rec"
  ln -s "/opt/$pkg/AertonnTempo" "$root/usr/bin/aertonn-tempo"
  ln -s "/opt/$pkg/AertonnOnline" "$root/usr/bin/aertonn-online"
  ln -s "/opt/$pkg/AertonnImport" "$root/usr/bin/aertonn-import"
  ln -s aertonn-broadcast "$root/usr/bin/$pkg"
  ln -s aertonn-broadcast "$root/usr/bin/sintoniza-emi"
  ln -s aertonn-production "$root/usr/bin/sintoniza-pro"
  ln -s aertonn-production "$root/usr/bin/sintoniza-schedule"
  ln -s aertonn-production "$root/usr/bin/sintoniza-production"
  ln -s aertonn-rec "$root/usr/bin/sintoniza-rec"
  ln -s aertonn-tempo "$root/usr/bin/sintoniza-tempo"
  ln -s aertonn-online "$root/usr/bin/sintoniza-online"
  ln -s aertonn-import "$root/usr/bin/radio-import"
  # The user manual: in the package's documentation folder, and a menu entry that opens it in the desktop's language.
  mkdir -p "$root/usr/share/doc/$pkg"
  cp "$1"/Aertonn-Manual*.pdf "$root/usr/share/doc/$pkg/" 2>/dev/null || true
  cat > "$root/usr/bin/aertonn-manual" <<'SH'
#!/bin/sh
# Opens the Aertonn user manual, in Portuguese when the desktop is in Portuguese.
doc=/usr/share/doc/radio-playout
case "${LANGUAGE:-${LC_ALL:-${LC_MESSAGES:-$LANG}}}" in
  pt*) [ -f "$doc/Aertonn-Manual-PT.pdf" ] && exec xdg-open "$doc/Aertonn-Manual-PT.pdf" ;;
esac
exec xdg-open "$doc/Aertonn-Manual.pdf"
SH
  ln -s aertonn-manual "$root/usr/bin/sintoniza-manual"
  cp "$ROOT/packaging/linux/$pkg.desktop" "$ROOT/packaging/linux/$pkg-schedule.desktop" "$ROOT/packaging/linux/$pkg-import.desktop" \
    "$ROOT/packaging/linux/$pkg-rec.desktop" "$ROOT/packaging/linux/$pkg-tempo.desktop" "$ROOT/packaging/linux/$pkg-online.desktop" \
    "$ROOT/packaging/linux/$pkg-manual.desktop" \
    "$root/usr/share/applications/"
  cp "$ROOT/packaging/linux/$pkg.png" "$ROOT/packaging/linux/$pkg-schedule.png" "$ROOT/packaging/linux/$pkg-import.png" \
    "$ROOT/packaging/linux/$pkg-rec.png" "$ROOT/packaging/linux/$pkg-tempo.png" "$ROOT/packaging/linux/$pkg-online.png" \
    "$root/usr/share/icons/hicolor/512x512/apps/"

  find "$root" -type d -exec chmod 755 {} +
  find "$root" -type f -exec chmod 644 {} +
  chmod 755 "$root/opt/$pkg/$EXE" "$root/opt/$pkg/AertonnProduction" "$root/opt/$pkg/AertonnRec" "$root/opt/$pkg/AertonnTempo" "$root/opt/$pkg/AertonnOnline" \
    "$root/opt/$pkg/AertonnImport" "$root/usr/bin/aertonn-manual"
}

# Package versions must start with a digit; untagged builds are 0.0.0~git<hash>. $1 = what may not appear (- for rpm).
package_version() {
  local v=${version#v}
  [[ $v =~ ^[0-9] ]] || v="0.0.0~git$v"
  echo "${v//$1/\~}"
}

deb() { # $1 = publish dir
  local pkg=radio-playout debver root file
  debver="$(package_version _)-1"
  file="$DIST/aertonn_${debver}_amd64.deb"
  root="$(mktemp -d)"

  echo "▶ Building $pkg $debver .deb"
  linux_tree "$1" "$root"
  mkdir -p "$root/DEBIAN"
  cat > "$root/DEBIAN/control" <<CTL
Package: $pkg
Version: $debver
Architecture: amd64
Maintainer: César Araújo <cesarsilvaaraujo@gmail.com>
Homepage: https://cesararaujo.net
Installed-Size: $(du -sk "$root" | cut -f1)
Depends: libasound2t64 | libasound2, libfontconfig1, libx11-6, libice6, libsm6, libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66
Section: sound
Priority: optional
Description: Aertonn - radio automation, production and recording
 Aertonn Broadcast (on-air playout with crossfades, cartwall, cue points and
 Icecast/Shoutcast streaming), Aertonn Production (library, schedule and
 advertising), Aertonn Rec (the broadcast recorder), Aertonn Tempo
 (the studio clock) and Aertonn Online (the stream sender).
CTL

  fakeroot dpkg-deb --build "$root" "$file" >/dev/null
  rm -rf "$root"
  echo "→ $file"
}

# Fedora, RHEL, openSUSE…: the same files as the .deb. The app is self-contained (its own .NET), so rpm isn't left
# to work out dependencies from its libraries: only the system ones it needs are listed. A marker file tells the
# in-app updater it was installed from an .rpm.
rpm_package() { # $1 = publish dir
  local pkg=radio-playout rpmver top stage file
  if ! command -v rpmbuild >/dev/null; then
    echo "⚠ rpmbuild not found, skipping the .rpm (install it: sudo apt install rpm, or dnf install rpm-build)" >&2
    return
  fi
  rpmver="$(package_version -)"
  top="$(mktemp -d)"
  stage="$top/stage"
  file="$DIST/aertonn-$rpmver-1.x86_64.rpm"

  echo "▶ Building $pkg $rpmver .rpm"
  linux_tree "$1" "$stage"
  echo "rpm" > "$stage/opt/$pkg/package-rpm"
  chmod 644 "$stage/opt/$pkg/package-rpm"
  mkdir -p "$top/SPECS" "$top/RPMS"
  cat > "$top/SPECS/$pkg.spec" <<SPEC
Name:           $pkg
Version:        $rpmver
Release:        1
Summary:        Aertonn - radio automation, production and recording
License:        Proprietary
URL:            https://cesararaujo.net
Packager:       César Araújo <cesarsilvaaraujo@gmail.com>
BuildArch:      x86_64
AutoReqProv:    no
Requires:       alsa-lib, fontconfig, libX11, libICE, libSM, libicu

%global debug_package %{nil}
%global __os_install_post %{nil}
%define _build_id_links none

%description
Broadcast radio playout with crossfades, cartwall, cue points and
Icecast/Shoutcast streaming.

%install
cp -a "$stage"/. %{buildroot}/

%files
/opt/$pkg
/usr/bin/$pkg
/usr/bin/aertonn-*
/usr/bin/radio-import
/usr/bin/sintoniza-emi
/usr/bin/sintoniza-rec
/usr/bin/sintoniza-tempo
/usr/bin/sintoniza-online
/usr/bin/sintoniza-pro
/usr/bin/sintoniza-production
/usr/bin/sintoniza-schedule
/usr/bin/sintoniza-manual
/usr/share/doc/$pkg
/usr/share/applications/$pkg-manual.desktop
/usr/share/applications/$pkg.desktop
/usr/share/applications/$pkg-schedule.desktop
/usr/share/applications/$pkg-import.desktop
/usr/share/applications/$pkg-rec.desktop
/usr/share/applications/$pkg-tempo.desktop
/usr/share/applications/$pkg-online.desktop
/usr/share/icons/hicolor/512x512/apps/$pkg.png
/usr/share/icons/hicolor/512x512/apps/$pkg-schedule.png
/usr/share/icons/hicolor/512x512/apps/$pkg-import.png
/usr/share/icons/hicolor/512x512/apps/$pkg-rec.png
/usr/share/icons/hicolor/512x512/apps/$pkg-tempo.png
/usr/share/icons/hicolor/512x512/apps/$pkg-online.png
SPEC

  rpmbuild -bb --quiet --define "_topdir $top" "$top/SPECS/$pkg.spec" >/dev/null
  mv "$top"/RPMS/x86_64/*.rpm "$file"
  rm -rf "$top"
  echo "→ $file"
}

# macOS: six apps per Mac type (Apple Silicon arm64, Intel x64): Aertonn Broadcast.app, and Aertonn Production.app,
# Aertonn Rec.app, Aertonn Tempo.app, Aertonn Online.app and Aertonn Import.app (launchers that start its
# AertonnProduction, AertonnRec, AertonnTempo or AertonnOnline program, or it
# with --import). On a Mac they are signed (ad hoc, or with
# the Developer ID in MAC_SIGN_IDENTITY) and put in a .dmg; on Linux they go in a .zip, signed ad hoc only if rcodesign
# is installed: an Apple Silicon Mac won't start an unsigned app (sign it there with codesign, see the README).
# The apps' signature, from the inside out (each file in Contents/MacOS, then the bundle), as Apple wants: with a
# Developer ID (MAC_SIGN_IDENTITY="Developer ID Application: Name (TEAMID)") and the hardened runtime, for
# notarization; without one, ad hoc (macOS then asks once before opening them, see the README).
sign_bundle() { # $1 = .app
  local identity=${MAC_SIGN_IDENTITY:--} f ftype bundle_exec
  local base_args=(--force --sign "$identity")
  local macho_args=("${base_args[@]}")
  [[ $identity != - ]] && {
    base_args+=(--timestamp)
    macho_args+=(--options runtime --timestamp --entitlements "$ROOT/packaging/macos/entitlements.plist")
  }
  bundle_exec=$(/usr/libexec/PlistBuddy -c "Print CFBundleExecutable" "$1/Contents/Info.plist" 2>/dev/null || true)
  while IFS= read -r -d '' f; do
    [[ -n $bundle_exec && "$(basename "$f")" == "$bundle_exec" ]] && continue
    ftype=$(file -b "$f")
    if grep -q "Mach-O" <<<"$ftype"; then
      codesign "${macho_args[@]}" "$f" 2>/dev/null || codesign "${macho_args[@]}" "$f"
    else
      codesign "${base_args[@]}" "$f" 2>/dev/null || codesign "${base_args[@]}" "$f"
    fi
  done < <(find "$1/Contents/MacOS" -type f -print0)
  codesign "${macho_args[@]}" "$1"
  codesign --verify --strict "$1" || { echo "⚠ $1: the signature doesn't verify" >&2; return 1; }
}

# Notarization (Developer ID only): Apple checks the disk image and returns a ticket, stapled to it, so the apps open
# without a warning on any Mac, even offline. MAC_NOTARY_PROFILE names the credentials kept in the keychain with
#   xcrun notarytool store-credentials <profile> --apple-id <id> --team-id <TEAMID> --password <app-specific password>
notarize() { # $1 = .dmg
  local identity=${MAC_SIGN_IDENTITY:--}
  [[ $identity == - ]] && return 0
  codesign --force --timestamp --sign "$identity" "$1"
  if [[ -z ${MAC_NOTARY_PROFILE:-} ]]; then
    echo "⚠ Signed but not notarized (MAC_NOTARY_PROFILE isn't set): macOS will still warn the first time." >&2
    return 0
  fi
  echo "▶ Notarizing $(basename "$1") (a few minutes)"
  xcrun notarytool submit "$1" --keychain-profile "$MAC_NOTARY_PROFILE" --wait
  xcrun stapler staple "$1"
  spctl --assess --type open --context context:primary-signature -v "$1" || true
}

# A launcher app's program: compiled from launcher.c when a C compiler is there (a Mac), else the script.
launcher() { # $1 = where, $2 = program in Aertonn Broadcast.app, $3 = its argument, $4 = title, $5 = the script
  if command -v clang >/dev/null && [[ "$(uname -s)" == Darwin ]]; then
    clang -O2 -arch "$( [[ $rid == osx-arm64 ]] && echo arm64 || echo x86_64 )" -mmacosx-version-min=12.0 \
      -DPROGRAM="\"$2\"" -DARGUMENT="\"$3\"" -DTITLE="\"$4\"" "$ROOT/packaging/macos/launcher.c" -o "$1"
  else
    cp "$5" "$1"
  fi
}

# The Developer ID to sign with: MAC_SIGN_IDENTITY, else the only "Developer ID Application" certificate in the
# keychain (none: ad hoc). The notary profile: MAC_NOTARY_PROFILE, else "sintoniza" if it was stored (see the README).
mac_signing() {
  if [[ -z ${MAC_SIGN_IDENTITY:-} ]] && command -v security >/dev/null; then
    local ids
    ids=$(security find-identity -v -p codesigning | grep -o '"Developer ID Application: [^"]*"' | tr -d '"' | sort -u)
    if [[ $(grep -c . <<<"$ids") == 1 ]]; then
      export MAC_SIGN_IDENTITY=$ids
    elif [[ -n $ids ]]; then
      echo "⚠ Several Developer ID certificates: choose one with MAC_SIGN_IDENTITY=\"…\"" >&2
      echo "$ids" | sed 's/^/    /' >&2
      exit 1
    fi
  fi
  if [[ -n ${MAC_SIGN_IDENTITY:-} && -z ${MAC_NOTARY_PROFILE:-} ]] \
     && xcrun notarytool history --keychain-profile sintoniza >/dev/null 2>&1; then
    export MAC_NOTARY_PROFILE=sintoniza
  fi
  echo "▶ macOS signing: ${MAC_SIGN_IDENTITY:-ad hoc (no Developer ID certificate found)}; notarized: ${MAC_NOTARY_PROFILE:-no}"
}

mac() {
  mac_signing
  local native="$ROOT/native/osx" rid out pkg app sched imp stage file appname="Aertonn Broadcast" rec tempo online
  if [[ -z "$(ls -A "$native" 2>/dev/null)" || ! -e "$native/libbassflac.dylib" ]]; then
    "$ROOT/scripts/fetch-bass.sh" osx
  fi
  for rid in osx-arm64 osx-x64; do
    pkg="Aertonn-$version-macos-${rid#osx-}"
    out="$DIST/$pkg"
    rm -rf "$out"
    app="$out/$appname.app"
    sched="$out/Aertonn Production.app"
    imp="$out/Aertonn Import.app"
    rec="$out/Aertonn Rec.app"
    tempo="$out/Aertonn Tempo.app"
    online="$out/Aertonn Online.app"
    mkdir -p "$rec/Contents/MacOS" "$rec/Contents/Resources" "$tempo/Contents/MacOS" "$tempo/Contents/Resources" \
      "$online/Contents/MacOS" "$online/Contents/Resources"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$sched/Contents/MacOS" "$sched/Contents/Resources" \
      "$imp/Contents/MacOS" "$imp/Contents/Resources"

    echo "▶ Publishing $rid"
    for project in "$PROJECT" "$ROOT/src/Aertonn.Production" "$ROOT/src/Aertonn.Rec" "$ROOT/src/Aertonn.Tempo" "$ROOT/src/Aertonn.Online" "$ROOT/src/Aertonn.Import"; do
      dotnet publish "$project" -c Release -r "$rid" --self-contained -p:PublishReadyToRun=true \
        -p:DebugType=none -p:DebugSymbols=false -p:Version="$appver" -p:InformationalVersion="${version#v}" -o "$app/Contents/MacOS"
    done
    cp "$ROOT/README.md" "$out/"
    # The user manual: next to the apps on the disk image, and inside the main app (Settings → About opens it).
    cp "$ROOT"/docs/manual/Aertonn-Manual*.pdf "$out/" 2>/dev/null || true
    cp "$ROOT"/docs/manual/Aertonn-Manual*.pdf "$app/Contents/MacOS/" 2>/dev/null || true
    sed "s/@VERSION@/$appver/g" "$ROOT/packaging/macos/Info.plist" > "$app/Contents/Info.plist"
    cp "$ROOT/packaging/macos/icon.icns" "$app/Contents/Resources/"
    sed "s/@VERSION@/$appver/g" "$ROOT/packaging/macos/Schedule-Info.plist" > "$sched/Contents/Info.plist"
    cp "$ROOT/packaging/macos/schedule.icns" "$sched/Contents/Resources/"
    launcher "$sched/Contents/MacOS/aertonn-production" AertonnProduction "" "Aertonn Production" "$ROOT/packaging/macos/aertonn-production"
    sed "s/@VERSION@/$appver/g" "$ROOT/packaging/macos/Import-Info.plist" > "$imp/Contents/Info.plist"
    cp "$ROOT/packaging/macos/import.icns" "$imp/Contents/Resources/"
    launcher "$imp/Contents/MacOS/aertonn-import" "$EXE" --import "Aertonn Import" "$ROOT/packaging/macos/aertonn-import"
    sed "s/@VERSION@/$appver/g" "$ROOT/packaging/macos/Rec-Info.plist" > "$rec/Contents/Info.plist"
    cp "$ROOT/packaging/macos/rec.icns" "$rec/Contents/Resources/"
    launcher "$rec/Contents/MacOS/aertonn-rec" AertonnRec "" "Aertonn Rec" "$ROOT/packaging/macos/aertonn-rec"
    sed "s/@VERSION@/$appver/g" "$ROOT/packaging/macos/Tempo-Info.plist" > "$tempo/Contents/Info.plist"
    cp "$ROOT/packaging/macos/tempo.icns" "$tempo/Contents/Resources/"
    launcher "$tempo/Contents/MacOS/aertonn-tempo" AertonnTempo "" "Aertonn Tempo" "$ROOT/packaging/macos/aertonn-tempo"
    sed "s/@VERSION@/$appver/g" "$ROOT/packaging/macos/Online-Info.plist" > "$online/Contents/Info.plist"
    cp "$ROOT/packaging/macos/online.icns" "$online/Contents/Resources/"
    launcher "$online/Contents/MacOS/aertonn-online" AertonnOnline "" "Aertonn Online" "$ROOT/packaging/macos/aertonn-online"
    chmod +x "$app/Contents/MacOS/$EXE" "$app/Contents/MacOS/AertonnProduction" "$app/Contents/MacOS/AertonnRec" \
      "$app/Contents/MacOS/AertonnTempo" "$app/Contents/MacOS/AertonnOnline" "$app/Contents/MacOS/AertonnImport" "$sched/Contents/MacOS/aertonn-production" \
      "$imp/Contents/MacOS/aertonn-import" "$rec/Contents/MacOS/aertonn-rec" "$tempo/Contents/MacOS/aertonn-tempo" \
      "$online/Contents/MacOS/aertonn-online"

    echo "▶ Signing $pkg"
    if command -v codesign >/dev/null; then
      for bundle in "$app" "$sched" "$rec" "$tempo" "$online" "$imp"; do sign_bundle "$bundle"; done
    elif command -v rcodesign >/dev/null; then
      rcodesign sign "$app" >/dev/null && rcodesign sign "$sched" >/dev/null && rcodesign sign "$rec" >/dev/null && rcodesign sign "$tempo" >/dev/null && rcodesign sign "$online" >/dev/null && rcodesign sign "$imp" >/dev/null
    elif [[ $rid == osx-arm64 ]]; then
      echo "⚠ Not signed (no codesign or rcodesign): on an Apple Silicon Mac run once" >&2
      echo "    codesign --force --deep --sign - \"/Applications/$appname.app\" \"/Applications/Aertonn Production.app\" \"/Applications/Aertonn Rec.app\" \"/Applications/Aertonn Tempo.app\" \"/Applications/Aertonn Online.app\" \"/Applications/Aertonn Import.app\"" >&2
    fi

    echo "▶ Packaging $pkg"
    if command -v hdiutil >/dev/null; then
      # The disk image: the apps and a link to Applications to drag them onto.
      stage="$(mktemp -d)"
      cp -R "$app" "$sched" "$rec" "$tempo" "$online" "$imp" "$out/README.md" "$stage/"
      cp "$out"/Aertonn-Manual*.pdf "$stage/" 2>/dev/null || true
      ln -s /Applications "$stage/Applications"
      file="$DIST/$pkg.dmg"
      rm -f "$file"
      hdiutil create -quiet -volname "Aertonn $version" -srcfolder "$stage" -fs HFS+ -format UDZO "$file"
      rm -rf "$stage"
      notarize "$file"
    else
      file="$DIST/$pkg.zip"
      rm -f "$file"
      (cd "$out" && zip -qry "$file" "$appname.app" "Aertonn Production.app" "Aertonn Rec.app" "Aertonn Tempo.app" "Aertonn Online.app" "Aertonn Import.app" README.md Aertonn-Manual*.pdf)
    fi
    echo "→ $file"
  done
}

case $target in
  all)
    build win
    build linux
    if [[ "$(uname -s)" == Darwin ]]; then mac; fi
    ;;
  mac) mac ;;
  win-zip) build win ;;
  *)   build "$target" ;;
esac
