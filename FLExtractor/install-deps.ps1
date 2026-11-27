# Installs the Python dependencies FLExtractor needs for stem separation (Demucs).
# Compatible with Windows PowerShell 5.1. Downloads several GB (PyTorch + models).
#
# Usage:  powershell -ExecutionPolicy Bypass -File .\install-deps.ps1 [-Python python]
#
# For GPU acceleration, install a CUDA build of PyTorch first, e.g.:
#   python -m pip install torch torchaudio --index-url https://download.pytorch.org/whl/cu124
param(
    [string]$Python = "python"
)

$ErrorActionPreference = "Stop"

function Test-PythonCommand {
    param([string]$Exe)
    try {
        $version = & $Exe --version 2>&1
        if ($LASTEXITCODE -eq 0) { return [string]$version }
    } catch { }
    return $null
}

Write-Host "Checking Python ($Python)..."
$version = Test-PythonCommand $Python
if (-not $version -and $Python -eq "python") {
    # Fall back to the Windows py launcher.
    $version = Test-PythonCommand "py"
    if ($version) { $Python = "py" }
}
if (-not $version) {
    Write-Host "Python was not found. Install Python 3.10+ from https://www.python.org/downloads/ (tick 'Add python.exe to PATH') and re-run this script." -ForegroundColor Red
    exit 1
}
Write-Host "Found $version"

Write-Host "Installing/upgrading demucs and soundfile (this can take a while)..."
& $Python -m pip install --upgrade pip
& $Python -m pip install --upgrade demucs soundfile
if ($LASTEXITCODE -ne 0) {
    Write-Host "pip install failed (exit code $LASTEXITCODE)." -ForegroundColor Red
    exit $LASTEXITCODE
}

Write-Host "Checking demucs import..."
& $Python -c "import demucs; print('demucs', getattr(demucs, '__version__', 'installed'))"
if ($LASTEXITCODE -ne 0) {
    Write-Host "demucs could not be imported after installation." -ForegroundColor Red
    exit 1
}

Write-Host "Checking PyTorch CUDA support..."
$cudaScript = "import torch; print('torch', torch.__version__); print('CUDA available:', torch.cuda.is_available()); print('GPU:', torch.cuda.get_device_name(0) if torch.cuda.is_available() else 'none (CPU separation will be slower)')"
& $Python -c $cudaScript

Write-Host "Done. FLExtractor can now separate stems with: $Python -m demucs" -ForegroundColor Green
