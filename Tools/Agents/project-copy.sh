#!/bin/bash
# A temporary copy of the project for batch runs: the user's Editor keeps the original open, two Unity processes cannot share a folder.
#   project-copy.sh make                                copy the project, about 2 minutes
#   project-copy.sh run <Class.Method> [seconds] [...]  batch run in the copy, 600 seconds by default; -quit for methods that do not exit themselves
#   project-copy.sh path                                folder of the copy
#   project-copy.sh drop                                delete the copy with everything changed in it
# Every copy is named after its folder, so the saves of the player and of other copies stay untouched. Never bring its ProjectSettings.asset back.
S=$(cd "$(dirname "$0")/../.." && pwd); C=$(cygpath -m "${ROOM_HORROR_COPY:-${TMPDIR:-/tmp}/room-horror-copy}"); U=$(cygpath -u "$C"); SW=$(cygpath -w "$S")
case "$1" in
path) echo "$C" ;;
make)
  [ -e "$U" ] && { echo "the copy exists already: $C (drop deletes it with the changes in it)"; exit 1; }
  # Full paths: a bare "Build" would also drop folders of that name inside the packages of Library.
  # ilpp.pid: Unity in the copy would stop the helper of the Editor that is open.
  MSYS_NO_PATHCONV=1 robocopy "$(cygpath -w "$S")" "$(cygpath -w "$U")" /E /MT:8 /R:1 /W:1 /NFL /NDL /NJH /NP \
    /XD "$SW\.git" "$SW\Temp" "$SW\Logs" "$SW\obj" "$SW\Build" "$SW\Builds" /XF ArtifactDB-lock SourceAssetDB-lock ilpp.pid > "$U.txt"
  [ $? -lt 8 ] || { echo "copying failed, see $U.txt"; exit 1; }
  # The build graph holds the path of the project: the first build of the copy would write wrong paths of the scripts, and the scene would lose them.
  rm -f "$U"/Library/Bee/*.dag*
  rm -f "$U.txt"; sed -i "s/^  productName: .*/  productName: $(basename "$U")/" "$U/ProjectSettings/ProjectSettings.asset"
  echo "$C" ;;
run)
  [ -d "$U/Assets" ] || { echo "no copy yet, run: project-copy.sh make"; exit 1; }
  [ -n "$2" ] || { echo "usage: project-copy.sh run <Class.Method> [seconds] [...]"; exit 1; }
  FREE=$(powershell -NoProfile -Command "[int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1024)")
  [ "$FREE" -ge 2500 ] || { echo "only $FREE MB of memory are free, Unity is not started"; exit 8; }
  mkdir "$U.lock" 2>/dev/null || { echo "another run is using the copy ($U.lock)"; exit 9; }
  trap 'rmdir "$U.lock"' EXIT
  V=$(sed -n 's/^m_EditorVersion: //p' "$U/ProjectSettings/ProjectVersion.txt" | tr -d '\r'); mkdir -p "$U/Logs"; L="$U/Logs/$2.log"; T=$SECONDS
  timeout -k 5 "${3:-600}" "/c/Program Files/Unity/Hub/Editor/$V/Editor/Unity.exe" -batchmode -projectPath "$C" -executeMethod "$2" -logFile "$(cygpath -m "$L")" "${@:4}"
  R=$?; echo "exit $R after $((SECONDS-T)) s, log: $L"
  grep -aqF "The referenced script" "$L" && echo "the copy has lost its scripts: drop it and make it again"
  grep -anE "error CS[0-9]+|Exception|passed|FAILED|Aborting batchmode" "$L" | sort -u -k2 | cut -c1-260 | head -40
  exit $R ;;
drop)
  [ -d "$U/Assets" ] || { echo "no copy"; exit 0; }
  [ "$(cd "$U" && pwd)" != "$S" ] || { echo "this is the project itself"; exit 1; }
  rm -rf "$U"; echo "deleted $C" ;;
*) sed -n '2,7p' "$0" | cut -c3- ;;
esac
