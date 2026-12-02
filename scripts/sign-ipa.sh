#!/usr/bin/env bash
set -euo pipefail

: "${IOS_CERTIFICATE_BASE64:?Configure o certificado Apple em IOS_CERTIFICATE_BASE64}"
: "${IOS_CERTIFICATE_PASSWORD:?Configure IOS_CERTIFICATE_PASSWORD}"
: "${IOS_PROFILE_BASE64:?Configure IOS_PROFILE_BASE64}"

temp="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/assinador-sign.XXXXXXXX")"
keychain="$temp/apple-signing.keychain-db"
profiles="$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles"
legacy_profiles="$HOME/Library/MobileDevice/Provisioning Profiles"
installed_profile=""
installed_legacy_profile=""
cleanup() {
    security delete-keychain "$keychain" >/dev/null 2>&1 || true
    [[ -z "$installed_profile" ]] || rm -f "$installed_profile"
    [[ -z "$installed_legacy_profile" ]] || rm -f "$installed_legacy_profile"
    rm -f "$temp/cert.p12" "$temp/profile.mobileprovision" "$temp/profile.plist"
    rmdir "$temp" 2>/dev/null || true
}
trap cleanup EXIT

printf '%s' "$IOS_CERTIFICATE_BASE64" | base64 -D > "$temp/cert.p12"
printf '%s' "$IOS_PROFILE_BASE64" | base64 -D > "$temp/profile.mobileprovision"
password="$(openssl rand -hex 24)"
security create-keychain -p "$password" "$keychain"
security set-keychain-settings -lut 3600 "$keychain"
security unlock-keychain -p "$password" "$keychain"
security import "$temp/cert.p12" -k "$keychain" -P "$IOS_CERTIFICATE_PASSWORD" -T /usr/bin/codesign
security set-key-partition-list -S apple-tool:,apple: -s -k "$password" "$keychain" >/dev/null
unset IOS_CERTIFICATE_BASE64 IOS_CERTIFICATE_PASSWORD IOS_PROFILE_BASE64 password

security cms -D -i "$temp/profile.mobileprovision" > "$temp/profile.plist"
uuid="$(/usr/libexec/PlistBuddy -c 'Print :UUID' "$temp/profile.plist")"
[[ "$uuid" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]]
app_id="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:application-identifier' "$temp/profile.plist")"
[[ "${app_id#*.}" == com.jhonju.assinador ]]
identity="$(security find-identity -v -p codesigning "$keychain" | awk -F '"' '/"Apple (Development|Distribution):/ && !found { print $2; found=1 }')"
[[ "$identity" == "Apple Development: "* || "$identity" == "Apple Distribution: "* ]]
mkdir -p "$profiles" "$legacy_profiles"
profile_name="$uuid.mobileprovision"
if [[ -f "$profiles/$profile_name" ]]; then
    cmp -s "$temp/profile.mobileprovision" "$profiles/$profile_name"
else
    installed_profile="$profiles/$profile_name"
    cp "$temp/profile.mobileprovision" "$installed_profile"
fi
if [[ -f "$legacy_profiles/$profile_name" ]]; then
    cmp -s "$temp/profile.mobileprovision" "$legacy_profiles/$profile_name"
else
    installed_legacy_profile="$legacy_profiles/$profile_name"
    cp "$temp/profile.mobileprovision" "$installed_legacy_profile"
fi

mkdir -p artifacts/ipa

dotnet publish Assinador.iOS/Assinador.iOS.csproj -f net10.0-ios -c Release -r ios-arm64 \
    -p:BuildIpa=true -p:ArchiveOnBuild=true -p:ApplicationVersion="${GITHUB_RUN_NUMBER:-1}" \
    -p:CodesignKey="$identity" -p:CodesignProvision="$uuid" -p:CodesignKeychain="$keychain" \
    -p:IpaPackageDir="$PWD/artifacts/ipa"
compgen -G "artifacts/ipa/*.ipa" >/dev/null
