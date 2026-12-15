#!/usr/bin/env bash
set -Eeuo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=package-versions.sh
source "$script_dir/package-versions.sh"

assert_versions() {
  local branch="$1"
  local run_number="$2"
  local expected_core="$3"
  local expected_worker="$4"
  local actual
  actual="$(resolve_package_versions "$branch" "$run_number")"
  local expected
  expected="$(printf 'CORE_VERSION=%s\nWORKER_VERSION=%s' "$expected_core" "$expected_worker")"

  if [[ "$actual" != "$expected" ]]; then
    printf 'Version mapping failed for branch %s:\nExpected:\n%s\nActual:\n%s\n' \
      "$branch" "$expected" "$actual" >&2
    return 1
  fi
}

assert_versions "main" "42" "1.0.4" "1.0.5"
assert_versions "develop" "42" "1.0.4-dev.42" "1.0.5-dev.42"
assert_versions "feature/worker/trace-state" "42" \
  "1.0.4-feature-worker-trace-state.42" "1.0.5-feature-worker-trace-state.42"
assert_versions "bugfix/malformed_tracestate" "42" \
  "1.0.4-bugfix-malformed-tracestate.42" "1.0.5-bugfix-malformed-tracestate.42"

if resolve_package_versions "release/1.0" "42" >/dev/null 2>&1; then
  printf 'Unsupported release branch was unexpectedly accepted.\n' >&2
  exit 1
fi

if resolve_package_versions "main" "not-a-number" >/dev/null 2>&1; then
  printf 'Invalid run number was unexpectedly accepted.\n' >&2
  exit 1
fi

printf 'Package version mapping passed for main, develop, feature, bugfix and invalid inputs.\n'
