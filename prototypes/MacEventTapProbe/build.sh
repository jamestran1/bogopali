#!/bin/zsh
# PROTOTYPE, throwaway. Builds two sandboxed, ad-hoc signed bundles from one NativeAOT binary:
#   out/ProtoActive.app  (com.bogopali.proto-active)  active tap, swallows natively
#   out/ProtoListen.app  (com.bogopali.proto-listen)  listen-only tap, emulates swallowing
# and resets their TCC state. Launch them from Finder, never from Terminal.
set -euo pipefail
cd "${0:A:h}"

dotnet publish -c Release -o publish -v quiet
rm -rf out && mkdir out

cat > out/entitlements.plist <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>com.apple.security.app-sandbox</key><true/>
</dict></plist>
EOF

for variant in active listen; do
  name="Proto${(C)variant}"
  id="com.bogopali.proto-$variant"
  app="out/$name.app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  cp publish/MacEventTapProbe "$app/Contents/MacOS/$name"
  echo "$variant" > "$app/Contents/Resources/mode.txt"
  cat > "$app/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleIdentifier</key><string>$id</string>
  <key>CFBundleName</key><string>$name</string>
  <key>CFBundleExecutable</key><string>$name</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.0.1</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
</dict></plist>
EOF
  codesign --force --sign - --entitlements out/entitlements.plist "$app"
  codesign -d --entitlements - "$app" 2>/dev/null | grep -q app-sandbox && echo "$name signed with app-sandbox"
  /System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$app"
  tccutil reset All "$id" || true
  rm -f ~/Library/Containers/"$id"/Data/Library/Application\ Support/probe.log
done

echo
echo "Bundles in $(pwd)/out. Logs: ~/Library/Containers/com.bogopali.proto-<variant>/Data/Library/Application Support/probe.log"
