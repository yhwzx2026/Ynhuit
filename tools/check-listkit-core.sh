#!/usr/bin/env bash
# Core 依赖守卫：csproj 无包/项目引用，源码无 Avalonia/Android 引用。
set -euo pipefail
CORE="$(dirname "$0")/../Ynhuit.ListKit.Core"
fail=0
if grep -E "PackageReference|ProjectReference" "$CORE/Ynhuit.ListKit.Core.csproj"; then
  echo "FAIL: Core csproj 含引用"; fail=1
fi
if grep -rnE "using (Avalonia|Android)|Avalonia\.|Android\." "$CORE" --include='*.cs'; then
  echo "FAIL: Core 源码引用 Avalonia/Android"; fail=1
fi
[ "$fail" -eq 0 ] && echo "OK: Ynhuit.ListKit.Core 零 Avalonia/Android 依赖"
exit "$fail"
