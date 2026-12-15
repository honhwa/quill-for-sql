#!/usr/bin/env bash
# Renders the README demos (docs/media/quill-demo.* and quill-alias-rename.*, GIF and MP4) from Quill.Core itself
# (tools/demo: a made-up "Shop" database, the built-in settings and profile). Rerun it when the formatter or
# completion changes what the demo shows; `QuillDemo [rename] probe` prints every step as text.
#
# Runs in WSL with the Windows dotnet (dotnet.exe) and ffmpeg.
set -euo pipefail

root=$(git rev-parse --show-toplevel)
DOTNET="/mnt/c/Program Files/dotnet/dotnet.exe"
command -v ffmpeg >/dev/null || { echo "make-demo: ffmpeg is not installed" >&2; exit 1; }

# make-demo.sh [main|rename]: one demo, or both
render() {
    local demo=$1 out=$2 frames="$root/artifacts/demo-frames-$1"
    mkdir -p "$frames"
    "$DOTNET" "$(wslpath -w "$root/tools/demo/bin/Release/net8.0-windows/QuillDemo.dll")" "$demo" "$(wslpath -w "$frames")"
    (
        cd "$frames"
        ffmpeg -v error -y -f concat -safe 0 -i frames.txt -vf "fps=30,format=yuv420p" \
            -c:v libx264 -crf 18 -preset slow -movflags +faststart "$root/docs/media/$out.mp4"
        # No dithering: flat colors keep the text crisp. -vsync vfr keeps each frame's own delay.
        ffmpeg -v error -y -f concat -safe 0 -i frames.txt \
            -vf "scale=960:-1:flags=lanczos,split[a][b];[a]palettegen=stats_mode=full:max_colors=256[p];[b][p]paletteuse=dither=none" \
            -vsync vfr "$root/docs/media/$out.gif"
    )
    ls -l "$root/docs/media/$out.gif" "$root/docs/media/$out.mp4"
}

mkdir -p "$root/docs/media"
"$DOTNET" build "$(wslpath -w "$root/tools/demo/QuillDemo.csproj")" -c Release -nologo -v q
case "${1:-all}" in
    main) render main quill-demo ;;
    rename) render rename quill-alias-rename ;;
    all) render main quill-demo; render rename quill-alias-rename ;;
    *) echo "usage: tools/demo/make-demo.sh [main|rename]" >&2; exit 2 ;;
esac
