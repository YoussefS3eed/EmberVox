#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-1.0.0}"
ARCH="${2:-arm64}" # arm64 | x64
RID="osx-${ARCH}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
PUBLISH_DIR="${REPO_ROOT}/dist/publish-${RID}"
APP_DIR="${REPO_ROOT}/dist/EmberVox-${ARCH}.app"
DMG_STAGING="${REPO_ROOT}/dist/dmg-staging-${ARCH}"
OUT_DIR="${REPO_ROOT}/dist/installers"
DMG_PATH="${OUT_DIR}/EmberVox-${VERSION}-macos-${ARCH}.dmg"
PNG_ICON="${REPO_ROOT}/src/EmberVox.Desktop/Assets/embervox.png"

mkdir -p "${OUT_DIR}"
rm -rf "${PUBLISH_DIR}" "${APP_DIR}" "${DMG_STAGING}" "${DMG_PATH}"

echo "Publishing self-contained ${RID}..."
dotnet publish "${REPO_ROOT}/src/EmberVox.Desktop/EmberVox.Desktop.csproj" \
  -c Release -r "${RID}" --self-contained true \
  -p:Version="${VERSION}" \
  -o "${PUBLISH_DIR}" --nologo

# Strip non-target native runtimes
if [ -d "${PUBLISH_DIR}/runtimes" ]; then
  find "${PUBLISH_DIR}/runtimes" -mindepth 1 -maxdepth 1 -type d ! -name "${RID}" -exec rm -rf {} +
fi
find "${PUBLISH_DIR}" -name "*.pdb" -delete

# Build EmberVox.app bundle
mkdir -p "${APP_DIR}/Contents/MacOS" "${APP_DIR}/Contents/Resources"
cp -R "${PUBLISH_DIR}/"* "${APP_DIR}/Contents/MacOS/"
chmod +x "${APP_DIR}/Contents/MacOS/EmberVox.Desktop"

# Generate .icns from embervox.png using sips + iconutil
ICONSET_DIR="${REPO_ROOT}/dist/EmberVox.iconset"
rm -rf "${ICONSET_DIR}"
mkdir -p "${ICONSET_DIR}"
for s in 16 32 64 128 256 512; do
  sips -z "${s}" "${s}" "${PNG_ICON}" --out "${ICONSET_DIR}/icon_${s}x${s}.png" >/dev/null
done
sips -z 32 32 "${PNG_ICON}" --out "${ICONSET_DIR}/icon_16x16@2x.png" >/dev/null
sips -z 64 64 "${PNG_ICON}" --out "${ICONSET_DIR}/icon_32x32@2x.png" >/dev/null
sips -z 256 256 "${PNG_ICON}" --out "${ICONSET_DIR}/icon_128x128@2x.png" >/dev/null
sips -z 512 512 "${PNG_ICON}" --out "${ICONSET_DIR}/icon_256x256@2x.png" >/dev/null
sips -z 1024 1024 "${PNG_ICON}" --out "${ICONSET_DIR}/icon_512x512@2x.png" >/dev/null
iconutil -c icns "${ICONSET_DIR}" -o "${APP_DIR}/Contents/Resources/EmberVox.icns"
rm -rf "${ICONSET_DIR}"

cat > "${APP_DIR}/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>EmberVox</string>
  <key>CFBundleDisplayName</key><string>EmberVox</string>
  <key>CFBundleIdentifier</key><string>com.youssefs3eed.embervox</string>
  <key>CFBundleVersion</key><string>${VERSION}</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundleExecutable</key><string>EmberVox.Desktop</string>
  <key>CFBundleIconFile</key><string>EmberVox.icns</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>EmberVox uses your microphone to transcribe speech locally or via your configured cloud provider.</string>
</dict>
</plist>
EOF

echo "Ad-hoc signing ${APP_DIR}..."
codesign --force --deep --sign - "${APP_DIR}"

# Build DMG with /Applications drag-and-drop link
mkdir -p "${DMG_STAGING}"
cp -R "${APP_DIR}" "${DMG_STAGING}/EmberVox.app"
ln -s /Applications "${DMG_STAGING}/Applications"

echo "Creating DMG: ${DMG_PATH}..."
hdiutil create -volname "EmberVox ${VERSION}" -srcfolder "${DMG_STAGING}" -ov -format UDZO "${DMG_PATH}"
ls -lh "${DMG_PATH}"
