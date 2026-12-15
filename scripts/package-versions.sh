#!/usr/bin/env bash

# Resolve independent package versions for release, preview and feature builds.
# Keep this function side-effect free so CI can test it without publishing.
resolve_package_versions() {
  if [[ $# -ne 2 ]]; then
    printf 'Usage: resolve_package_versions <branch> <run-number>\n' >&2
    return 2
  fi

  local branch="$1"
  local run_number="$2"
  local core_base_version="1.0.4"
  local worker_base_version="1.0.5"
  local suffix=""

  if [[ ! "$run_number" =~ ^[0-9]+$ ]]; then
    printf 'Invalid GitHub Actions run number: %s\n' "$run_number" >&2
    return 2
  fi

  case "$branch" in
    main)
      ;;
    develop)
      suffix="-dev.${run_number}"
      ;;
    feature/*|bugfix/*)
      local safe_branch
      safe_branch="$(printf '%s' "$branch" | sed -E 's|/|-|g; s/[^A-Za-z0-9-]+/-/g; s/-+/-/g; s/^-|-$//g')"
      if [[ -z "$safe_branch" ]]; then
        printf 'Branch name cannot be converted to a NuGet prerelease label: %s\n' "$branch" >&2
        return 2
      fi
      suffix="-${safe_branch}.${run_number}"
      ;;
    *)
      printf 'Unsupported package publishing branch: %s\n' "$branch" >&2
      return 2
      ;;
  esac

  printf 'CORE_VERSION=%s%s\n' "$core_base_version" "$suffix"
  printf 'WORKER_VERSION=%s%s\n' "$worker_base_version" "$suffix"
}
