#!/usr/bin/env bash
# بوابة النشر: (١) كل القواعد المقفولة قبل النشر — (٢) فحص الحيّة بعد النشر.
set -e
DLL=tests/CodeBus.Tests/bin/Debug/net8.0/CodeBus.Tests.dll
echo "== ١) القواعد المقفولة قبل النشر =="
/workspace/dotnet/dotnet vstest "$DLL" --TestCaseFilter:"FullyQualifiedName~LockedRulesTests" | tail -3
echo "== ٢) فحص الحيّة بعد النشر =="
cd /workspace && node postdeploy_smoke.js
