#!/bin/bash
# Erases a disk image with the real code of ThixShred and looks at the raw file afterwards (wipe-check.yml, or by hand on a Mac).
#
#   scripts/wipe-check-macos.sh <work folder>
#
# The disk is a file of 96 MB attached with hdiutil: it belongs to the person who attached it, so no administrator rights are needed, and no other disk is ever named. The test itself refuses every
# disk that is not virtual.
set -euo pipefail

work="$1"
image="$work/thixshred-check.img"
marker='GEHEIM-4711'

rm -f "$image"
mkfile -n 96m "$image"
disk=$(hdiutil attach -nomount -imagekey diskimage-class=CRawDiskImage "$image" | head -1 | awk '{print $1}')
trap 'hdiutil detach "$disk" -force >/dev/null 2>&1 || true; rm -f "$image"' EXIT
[[ "$disk" =~ ^/dev/disk[0-9]+$ ]]

diskutil partitionDisk "$disk" 1 GPT 'MS-DOS FAT32' GEHEIM 100% >/dev/null
for _ in $(seq 1 60000); do printf '%s ' "$marker"; done >/Volumes/GEHEIM/geheim.txt
sync
diskutil list "$disk"
before=$(LC_ALL=C grep -a -o "$marker" "$image" | wc -l | tr -d ' ')
echo "marker before: $before times"
[[ "$before" -ge 50000 ]]

THIXSHRED_VIRTUAL_DISK="$disk" dotnet test tests/ThixShred.Tests --no-build --nologo --filter "FullyQualifiedName~VirtualDiskTests" --logger "console;verbosity=detailed" --blame-hang-timeout 8m

hdiutil detach "$disk" -force
after=$(LC_ALL=C grep -a -c "$marker" "$image" || true)
left=$(LC_ALL=C tr -d '\0' <"$image" | wc -c | tr -d ' ')
echo "marker after: $after, bytes that are not zero: $left"
[[ "$after" == 0 && "$left" == 0 ]]
echo 'Nothing is left.'
