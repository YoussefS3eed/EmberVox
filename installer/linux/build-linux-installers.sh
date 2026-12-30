#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-1.0.0}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
OUT_DIR="${REPO_ROOT}/dist/installers"
ICON_PNG="${REPO_ROOT}/src/EmberVox.Desktop/Assets/embervox.png"

mkdir -p "${OUT_DIR}"

publish_linux() {
  local rid="$1"
  local pub="${REPO_ROOT}/dist/publish-${rid}"
  rm -rf "${pub}"
  echo "Publishing self-contained ${rid}..."
  dotnet publish "${REPO_ROOT}/src/EmberVox.Desktop/EmberVox.Desktop.csproj" \
    -c Release -r "${rid}" --self-contained true \
    -p:Version="${VERSION}" \
    -o "${pub}" --nologo
  if [ -d "${pub}/runtimes" ]; then
    find "${pub}/runtimes" -mindepth 1 -maxdepth 1 -type d ! -name "${rid}" -exec rm -rf {} +
  fi
  find "${pub}" -name "*.pdb" -delete
  chmod +x "${pub}/EmberVox.Desktop"
}

build_deb() {
  local rid="$1"
  local deb_arch="$2"
  local pub="${REPO_ROOT}/dist/publish-${rid}"
  local pkg="${REPO_ROOT}/dist/deb-${deb_arch}"
  local out_deb="${OUT_DIR}/EmberVox-${VERSION}-linux-${deb_arch}.deb"
  rm -rf "${pkg}" "${out_deb}"

  mkdir -p "${pkg}/DEBIAN" "${pkg}/opt/embervox" "${pkg}/usr/bin" \
           "${pkg}/usr/share/applications" "${pkg}/usr/share/icons/hicolor/256x256/apps"
  cp -R "${pub}/"* "${pkg}/opt/embervox/"
  ln -s /opt/embervox/EmberVox.Desktop "${pkg}/usr/bin/embervox"
  cp "${ICON_PNG}" "${pkg}/usr/share/icons/hicolor/256x256/apps/embervox.png"

  cat > "${pkg}/usr/share/applications/embervox.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=EmberVox
Comment=Hybrid cloud + offline voice dictation
Exec=/usr/bin/embervox
Icon=embervox
Categories=AudioVideo;Utility;
Terminal=false
EOF

  cat > "${pkg}/DEBIAN/control" <<EOF
Package: embervox
Version: ${VERSION}
Section: utils
Priority: optional
Architecture: ${deb_arch}
Maintainer: Yousef Saeed <https://github.com/YoussefS3eed/EmberVox>
Description: Hybrid cloud + offline voice dictation desktop app (.NET 10 + Avalonia UI).
 Final as-is v1.0.0 release.
EOF

  dpkg-deb --build "${pkg}" "${out_deb}"
  ls -lh "${out_deb}"
}

build_rpm() {
  local pub="${REPO_ROOT}/dist/publish-linux-x64"
  local rpm_root="${REPO_ROOT}/dist/rpm-root"
  local out_rpm="${OUT_DIR}/EmberVox-${VERSION}-linux-x86_64.rpm"
  rm -rf "${rpm_root}" "${out_rpm}"

  mkdir -p "${rpm_root}/opt/embervox" "${rpm_root}/usr/bin" \
           "${rpm_root}/usr/share/applications" "${rpm_root}/usr/share/icons/hicolor/256x256/apps"
  cp -R "${pub}/"* "${rpm_root}/opt/embervox/"
  ln -s /opt/embervox/EmberVox.Desktop "${rpm_root}/usr/bin/embervox"
  cp "${ICON_PNG}" "${rpm_root}/usr/share/icons/hicolor/256x256/apps/embervox.png"
  cat > "${rpm_root}/usr/share/applications/embervox.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=EmberVox
Comment=Hybrid cloud + offline voice dictation
Exec=/usr/bin/embervox
Icon=embervox
Categories=AudioVideo;Utility;
Terminal=false
EOF

  fpm -s dir -t rpm -n embervox -v "${VERSION}" -a x86_64 \
    --description "Hybrid cloud + offline voice dictation desktop app" \
    --url "https://github.com/YoussefS3eed/EmberVox" \
    --license "MIT" \
    -C "${rpm_root}" \
    -p "${out_rpm}" \
    opt usr
  ls -lh "${out_rpm}"
}

build_appimage() {
  local pub="${REPO_ROOT}/dist/publish-linux-x64"
  local appdir="${REPO_ROOT}/dist/EmberVox.AppDir"
  local out_ai="${OUT_DIR}/EmberVox-${VERSION}-linux-x86_64.AppImage"
  rm -rf "${appdir}" "${out_ai}"

  mkdir -p "${appdir}/usr/bin" "${appdir}/usr/share/icons/hicolor/256x256/apps"
  cp -R "${pub}/"* "${appdir}/usr/bin/"
  cp "${ICON_PNG}" "${appdir}/embervox.png"
  cp "${ICON_PNG}" "${appdir}/usr/share/icons/hicolor/256x256/apps/embervox.png"

  cat > "${appdir}/embervox.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=EmberVox
Comment=Hybrid cloud + offline voice dictation
Exec=EmberVox.Desktop
Icon=embervox
Categories=AudioVideo;Utility;
Terminal=false
EOF

  cat > "${appdir}/AppRun" <<'EOF'
#!/usr/bin/env bash
HERE="$(dirname "$(readlink -f "$0")")"
exec "${HERE}/usr/bin/EmberVox.Desktop" "$@"
EOF
  chmod +x "${appdir}/AppRun"

  if [ ! -x "${REPO_ROOT}/dist/appimagetool" ]; then
    curl -sSL -o "${REPO_ROOT}/dist/appimagetool" \
      "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage"
    chmod +x "${REPO_ROOT}/dist/appimagetool"
  fi
  ARCH=x86_64 "${REPO_ROOT}/dist/appimagetool" --appimage-extract-and-run "${appdir}" "${out_ai}"
  ls -lh "${out_ai}"
}

publish_linux "linux-x64"
build_deb "linux-x64" "amd64"
build_rpm
build_appimage

publish_linux "linux-arm64"
build_deb "linux-arm64" "arm64"
