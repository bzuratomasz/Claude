using System.Diagnostics;
using System.Text;

namespace FLExtractor.Separation;

/// <summary>
/// Runs Demucs (https://github.com/facebookresearch/demucs) through Python to split a song into stems.
/// </summary>
/// <param name="pythonExe">Python executable that has <c>demucs</c> installed (e.g. "python" or a venv path).</param>
/// <param name="model">
/// Demucs model name:
/// <list type="bullet">
/// <item><c>htdemucs</c> - default, 4 stems (drums, bass, other, vocals).</item>
/// <item><c>htdemucs_ft</c> - fine-tuned 4-stem model; better quality, roughly 4x slower.</item>
/// <item><c>htdemucs_6s</c> - 6 stems; adds guitar and piano.</item>
/// </list>
/// </param>
public sealed class DemucsSeparator(string pythonExe, string model)
{
    private static readonly string[] StemOrder = ["drums", "bass", "other", "vocals", "guitar", "piano"];
    private const int StderrTailLines = 30;

    public string PythonExe { get; } = pythonExe;
    public string Model { get; } = model;

    /// <summary>Checks that Python runs and can import demucs.</summary>
    public bool IsAvailable(out string message)
    {
        const string hint =
            "Install it by running install-deps.ps1 from the FLExtractor folder, " +
            "or manually: python -m pip install demucs soundfile";
        try
        {
            var psi = CreateStartInfo();
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import demucs");

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Could not start '{PythonExe}'.");
            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();

            if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
            {
                TryKill(process);
                message = $"Timed out checking for demucs with '{PythonExe}'. {hint}";
                return false;
            }
            process.WaitForExit();
            _ = stdoutTask.Result;
            var stderr = stderrTask.Result;

            if (process.ExitCode == 0)
            {
                message = $"demucs is available ({PythonExe}, model {Model}).";
                return true;
            }

            message = $"Python '{PythonExe}' cannot import demucs: {LastLine(stderr)}. {hint}";
            return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            message = $"Python executable '{PythonExe}' was not found or could not start ({ex.Message}). " +
                      $"Install Python 3.10+ from python.org (tick 'Add to PATH') or pass --python. {hint}";
            return false;
        }
    }

    /// <summary>
    /// Separates <paramref name="wavPath"/> into stems and moves them into <paramref name="outputDir"/>.
    /// Returns the stem paths ordered drums, bass, other, vocals, guitar, piano (those that exist).
    /// </summary>
    public IReadOnlyList<string> Separate(string wavPath, string outputDir)
    {
        if (!File.Exists(wavPath)) throw new FileNotFoundException("Input WAV not found.", wavPath);

        var tempDir = Path.Combine(Path.GetTempPath(), "FLExtractor-demucs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var psi = CreateStartInfo();
            foreach (var arg in new[] { "-m", "demucs", "-n", Model, "-o", tempDir, "--filename", "{stem}.{ext}", Path.GetFullPath(wavPath) })
                psi.ArgumentList.Add(arg);

            var stderrTail = new Queue<string>();
            var tailLock = new object();

            using var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) Console.WriteLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                Console.Error.WriteLine(e.Data);
                lock (tailLock)
                {
                    stderrTail.Enqueue(e.Data);
                    while (stderrTail.Count > StderrTailLines) stderrTail.Dequeue();
                }
            };

            try
            {
                process.Start();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new InvalidOperationException($"Could not start Python '{PythonExe}': {ex.Message}", ex);
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                string tail;
                lock (tailLock) tail = string.Join(Environment.NewLine, stderrTail);
                throw new InvalidOperationException(
                    $"Demucs failed with exit code {process.ExitCode}.{Environment.NewLine}{tail}");
            }

            var modelDir = Path.Combine(tempDir, Model);
            var sourceDir = Directory.Exists(modelDir) ? modelDir : tempDir;
            var produced = Directory.GetFiles(sourceDir, "*.wav", SearchOption.AllDirectories);
            if (produced.Length == 0)
                throw new InvalidOperationException($"Demucs finished but produced no WAV stems in '{sourceDir}'.");

            Directory.CreateDirectory(outputDir);
            var result = new List<string>();
            foreach (var file in produced.OrderBy(StemRank).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var dest = Path.Combine(outputDir, Path.GetFileName(file));
                File.Move(file, dest, overwrite: true);
                result.Add(dest);
            }
            return result;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* best effort */ }
        }
    }

    private static int StemRank(string path)
    {
        var idx = Array.IndexOf(StemOrder, Path.GetFileNameWithoutExtension(path).ToLowerInvariant());
        return idx < 0 ? StemOrder.Length : idx;
    }

    private ProcessStartInfo CreateStartInfo()
    {
        var psi = new ProcessStartInfo(PythonExe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        return psi;
    }

    private static string LastLine(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? lines[^1] : "unknown error";
    }

    private static void TryKill(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
    }
}
