#!/usr/bin/env bash
set -euo pipefail

app_path="$1"
report_path="$2"
bundle_id=com.jhonju.assinador.smoke
mkdir -p "$report_path"
report_path="$(cd "$report_path" && pwd)"

runtime="$(xcrun simctl list runtimes -j | jq -r '[.runtimes[] | select(.isAvailable and .version == "26.5" and (.identifier | contains(".iOS-")))][0].identifier // empty')"
if [[ -z "$runtime" ]]; then
    echo "Runtime iOS 26.5 indisponível." >&2
    exit 1
fi
device="$(xcrun simctl create Assinador-CI com.apple.CoreSimulator.SimDeviceType.iPhone-17 "$runtime")"
cleanup() {
    xcrun simctl shutdown "$device" >/dev/null 2>&1 || true
    xcrun simctl delete "$device" >/dev/null 2>&1 || true
}
trap cleanup EXIT

xcrun simctl boot "$device"
xcrun simctl bootstatus "$device" -b
xcrun simctl install "$device" "$app_path"
container="$(xcrun simctl get_app_container "$device" "$bundle_id" data)"
test_output="$container/Library/Caches/assinador-smoke"

run_phase() {
    local phase="$1"
    local verdict="$test_output/$phase.txt"
    SIMCTL_CHILD_ASSINADOR_SMOKE_PHASE="$phase" xcrun simctl launch \
        --stdout="$report_path/$phase-stdout.log" --stderr="$report_path/$phase-stderr.log" "$device" "$bundle_id"
    for ((attempt = 0; attempt < 90; attempt++)); do
        if [[ -s "$verdict" ]]; then
            cp "$verdict" "$report_path/"
            if [[ "$(cat "$verdict")" != PASS ]]; then
                cat "$verdict" >&2
                tail -n 50 "$report_path/$phase-stdout.log" "$report_path/$phase-stderr.log" >&2 || true
                find "$test_output" -maxdepth 1 \( -name '*.pdf' -o -name '*.png' \) \
                    -exec cp {} "$report_path/" \;
                return 1
            fi
            xcrun simctl terminate "$device" "$bundle_id"
            return 0
        fi
        sleep 1
    done
    echo "Sem resultado da fase $phase em 90 segundos." | tee "$report_path/$phase.txt" >&2
    tail -n 30 "$report_path/$phase-stdout.log" "$report_path/$phase-stderr.log" >&2 || true
    xcrun simctl spawn "$device" log show --last 2m --style compact --predicate 'process == "Assinador"' \
        >"$report_path/$phase-simulador.log" 2>&1 || true
    return 1
}

run_phase import
run_phase restart
cp "$test_output/coassinado.pdf" "$report_path/"
