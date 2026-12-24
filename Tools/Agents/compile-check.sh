#!/bin/bash
# Compiles the game and editor scripts in a few seconds without starting Unity.
# usage: compile-check.sh [project folder]     needs the Library folder that Unity has made
# Prints the errors and the warnings of our own scripts, or "compiled". Serialization, shaders and prefabs are not checked.
P=$(cd "${1:-$(dirname "$0")/../..}" && pwd) || exit 1
cd "$P" || exit 1
V=$(sed -n 's/^m_EditorVersion: //p' ProjectSettings/ProjectVersion.txt | tr -d '\r')
E="/c/Program Files/Unity/Hub/Editor/$V/Editor/Data"
# The game that was built has a folder of its own, without the editor scripts.
D=$(dirname "$(ls -t Library/Bee/artifacts/*.dag/Assembly-CSharp-Editor.rsp 2>/dev/null | head -1)")
[ -f "$D/Assembly-CSharp.rsp" ] || { echo "no compiled scripts in $P/Library, open the project in Unity once"; exit 2; }
O=$(mktemp -d); trap 'rm -rf "$O"' EXIT; R=0

one() { # assembly, folder with our scripts: takes Unity's own compiler arguments, new files are added and deleted ones dropped
  python - "$D/$1.rsp" "$(cygpath -m "$O")/$1.rsp" "$(cygpath -m "$O")/$1.dll" "$2" <<'PY'
import sys, os, re
src, out, dll, folder = sys.argv[1:5]
editor = 'Editor' in os.path.basename(src)
own = [os.path.join(r, n).replace('\\', '/') for r, _, names in os.walk(folder) for n in names if n.endswith('.cs')]
own = sorted(p for p in own if ('/Editor/' in p) == editor)
keep = []
for line in open(src, encoding='utf-8').read().splitlines():
    s = line.strip().strip('"')
    if s.endswith('.cs') and not s.startswith(('-', '/')):
        if os.path.exists(s) and not s.startswith(folder + '/'): keep.append(line)
    elif re.match(r'[-/](out|refout|analyzer|additionalfile|a|generatedfilesout)', s): continue
    elif editor and 'Assembly-CSharp.ref.dll' in s: keep.append('-r:"%s/Assembly-CSharp.dll"' % os.path.dirname(dll))
    else: keep.append(line)
open(out, 'w', encoding='utf-8').write('\n'.join(keep + ['"%s"' % p for p in own] + ['-out:"%s"' % dll]))
PY
  "$E/NetCoreRuntime/dotnet.exe" exec "$(cygpath -m "$E")/DotNetSdkRoslyn/csc.dll" -nologo -noconfig "@$(cygpath -m "$O/$1.rsp")" 2>&1 \
    | grep -E "error|warning CS.*Assets.(Scripts|Editor)" | sort -u | head -40
  [ "${PIPESTATUS[0]}" -eq 0 ] || R=1
}

one Assembly-CSharp Assets/Scripts
[ $R -eq 0 ] && one Assembly-CSharp-Editor Assets/Editor
[ $R -eq 0 ] && echo compiled
exit $R
