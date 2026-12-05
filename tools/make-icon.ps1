# Regenerates the WPF application and archive icons from their SVG sources.
# Requires Python with PySide6 and Pillow.
& python (Join-Path $PSScriptRoot 'make-icons.py')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
