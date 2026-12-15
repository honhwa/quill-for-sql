#!/usr/bin/env bash
# Renders the README demos (docs/media/quill-demo and quill-alias-rename as GIF and MP4, quill-tabs and
# quill-history as MP4) from Quill's own code (tools/demo: a made-up "Shop" database, the built-in settings and
# profile; the tabs and history demos run Quill for SSMS's real tab list, notification and history windows with
# made-up data). Rerun it when what a demo shows changes; `QuillDemo [main|rename|tabs|history] probe` prints
# every step as text.
#
# The README shows the tabs and history demos in GitHub's video player, which plays only videos uploaded to GitHub:
# after rendering one again, drag its MP4 into a GitHub comment box and put the link it gives in the README.
#
# Runs in WSL with the Windows dotnet (dotnet.exe) and ffmpeg.
set -euo pipefail

root=$(git rev-parse --show-toplevel)
DOTNET="/mnt/c/Program Files/dotnet/dotnet.exe"
command -v ffmpeg >/dev/null || { echo "make-demo: ffmpeg is not installed" >&2; exit 1; }

# make-demo.sh [main|rename|tabs|history]: one demo, or all of them
render() {
    local demo=$1 out=$2 gif=${3:-gif} frames="$root/artifacts/demo-frames-$1"
    mkdir -p "$frames"
    "$DOTNET" "$(wslpath -w "$root/tools/demo/bin/Release/net8.0-windows/QuillDemo.dll")" "$demo" "$(wslpath -w "$frames")"
    (
        cd "$frames"
        ffmpeg -v error -y -f concat -safe 0 -i frames.txt -vf "fps=30,format=yuv420p" \
            -c:v libx264 -crf 18 -preset slow -movflags +faststart "$root/docs/media/$out.mp4"
        [ "$gif" = gif ] || exit 0
        # No dithering: flat colors keep the text crisp. -vsync vfr keeps each frame's own delay.
        ffmpeg -v error -y -f concat -safe 0 -i frames.txt \
            -vf "scale=960:-1:flags=lanczos,split[a][b];[a]palettegen=stats_mode=full:max_colors=256[p];[b][p]paletteuse=dither=none" \
            -vsync vfr "$root/docs/media/$out.gif"
    )
    ls -l "$root/docs/media/$out".*
}

mkdir -p "$root/docs/media"
"$DOTNET" build "$(wslpath -w "$root/tools/demo/QuillDemo.csproj")" -c Release -nologo -v q
case "${1:-all}" in
    main) render main quill-demo ;;
    rename) render rename quill-alias-rename ;;
    tabs) render tabs quill-tabs mp4 ;;
    history) render history quill-history mp4 ;;
    all) render main quill-demo; render rename quill-alias-rename; render tabs quill-tabs mp4; render history quill-history mp4 ;;
    *) echo "usage: tools/demo/make-demo.sh [main|rename|tabs|history]" >&2; exit 2 ;;
esac
