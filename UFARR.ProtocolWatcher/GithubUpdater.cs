using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UFARR.ProtocolWatcher;

internal sealed record DownloadedUpdate(string VersionTag, string TemporaryDirectory, string PayloadDirectory);

internal static class GithubUpdater
{
    private const string Repository = "IvanMomot2007/UFARR.ProtocolWatcher";
    private const string ArchiveName = "UFARR-Protocol-Watcher-win-x64.zip";
    private const string ChecksumName = ArchiveName + ".sha256";
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public static async Task<DownloadedUpdate?> DownloadLatestAsync(Version currentVersion, CancellationToken cancellationToken = default)
    {
        using var releaseResponse = await HttpClient.GetAsync(
            $"https://api.github.com/repos/{Repository}/releases/latest",
            cancellationToken);

        if (releaseResponse.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("В GitHub ещё нет опубликованных релизов. Сначала опубликуйте релиз с тегом вида v1.0.1.");
        }

        releaseResponse.EnsureSuccessStatusCode();
        using var releaseDocument = JsonDocument.Parse(await releaseResponse.Content.ReadAsStringAsync(cancellationToken));
        var release = releaseDocument.RootElement;
        string versionTag = release.GetProperty("tag_name").GetString()
            ?? throw new InvalidDataException("GitHub вернул релиз без тега версии.");
        string versionText = versionTag.StartsWith('v') ? versionTag[1..] : versionTag;

        if (!Version.TryParse(versionText, out var latestVersion))
        {
            throw new InvalidDataException($"Не удалось распознать версию релиза '{versionTag}'. Ожидается тег формата v1.0.1.");
        }

        if (latestVersion <= currentVersion)
        {
            return null;
        }

        JsonElement assets = release.GetProperty("assets");
        string archiveUrl = GetAssetUrl(assets, ArchiveName);
        string checksumUrl = GetAssetUrl(assets, ChecksumName);
        string temporaryDirectory = Path.Combine(Path.GetTempPath(), "UFARR-ProtocolWatcher", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);

        string archivePath = Path.Combine(temporaryDirectory, ArchiveName);
        using (var response = await HttpClient.GetAsync(archiveUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var destination = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await response.Content.CopyToAsync(destination, cancellationToken);
        }

        string expectedHash;
        using (var response = await HttpClient.GetAsync(checksumUrl, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            expectedHash = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        }

        byte[] expectedHashBytes = Convert.FromHexString(expectedHash);
        if (expectedHashBytes.Length != SHA256.HashSizeInBytes)
        {
            throw new InvalidDataException("Контрольная сумма релиза имеет неверный формат.");
        }

        await using (var archiveStream = File.OpenRead(archivePath))
        {
            byte[] actualHashBytes = await SHA256.HashDataAsync(archiveStream, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(expectedHashBytes, actualHashBytes))
            {
                throw new InvalidDataException("Контрольная сумма архива обновления не совпадает. Установка отменена.");
            }
        }

        string payloadDirectory = Path.Combine(temporaryDirectory, "payload");
        Directory.CreateDirectory(payloadDirectory);
        ZipFile.ExtractToDirectory(archivePath, payloadDirectory);

        string[] requiredFiles = { "UFARR.ProtocolWatcher.exe", "UFARR.PROTOCOL.ico", "gswin64c.exe", "gsdll64.dll" };
        foreach (string fileName in requiredFiles)
        {
            if (!File.Exists(Path.Combine(payloadDirectory, fileName)))
            {
                throw new InvalidDataException($"В архиве обновления отсутствует обязательный файл {fileName}.");
            }
        }

        return new DownloadedUpdate(versionTag, temporaryDirectory, payloadDirectory);
    }

    public static void StartInstaller(DownloadedUpdate update, string executablePath, string installDirectory, int processId)
    {
        string updateRoot = EscapePowerShellLiteral(update.TemporaryDirectory);
        string payloadPath = EscapePowerShellLiteral(update.PayloadDirectory);
        string targetDirectory = EscapePowerShellLiteral(installDirectory);
        string executableName = EscapePowerShellLiteral(Path.GetFileName(executablePath));

        string script = """
            $ErrorActionPreference = 'Stop'
            $targetProcessId = __PROCESS_ID__
            $updateRoot = '__UPDATE_ROOT__'
            $payloadPath = '__PAYLOAD_PATH__'
            $installPath = '__INSTALL_PATH__'
            $executableName = '__EXECUTABLE_NAME__'
            $backupPath = Join-Path $updateRoot 'backup'
            $applied = [System.Collections.Generic.List[string]]::new()

            try {
                while (Get-Process -Id $targetProcessId -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 500 }
                New-Item -ItemType Directory -Path $backupPath -Force | Out-Null
                $files = Get-ChildItem -LiteralPath $payloadPath -File -Recurse
                foreach ($source in $files) {
                    $relativePath = $source.FullName.Substring($payloadPath.Length).TrimStart([char[]]@(92, 47))
                    if ($relativePath -ieq 'config.txt' -or $relativePath -ieq 'error_log.txt') { continue }
                    $destination = Join-Path $installPath $relativePath
                    $destinationDirectory = Split-Path -Parent $destination
                    New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
                    $backupFile = Join-Path $backupPath $relativePath
                    if (Test-Path -LiteralPath $destination) {
                        $backupDirectory = Split-Path -Parent $backupFile
                        New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
                        Copy-Item -LiteralPath $destination -Destination $backupFile -Force
                    }
                    $applied.Add($relativePath)
                    Copy-Item -LiteralPath $source.FullName -Destination $destination -Force
                }
                Start-Process -FilePath (Join-Path $installPath $executableName) -WorkingDirectory $installPath
            }
            catch {
                $failure = $_.Exception.Message
                $rollbackFailures = [System.Collections.Generic.List[string]]::new()
                $paths = $applied.ToArray()
                [Array]::Reverse($paths)
                foreach ($relativePath in $paths) {
                    $destination = Join-Path $installPath $relativePath
                    $backupFile = Join-Path $backupPath $relativePath
                    try {
                        if (Test-Path -LiteralPath $backupFile) {
                            Copy-Item -LiteralPath $backupFile -Destination $destination -Force
                        } elseif (Test-Path -LiteralPath $destination) {
                            Remove-Item -LiteralPath $destination -Force
                        }
                    } catch {
                        $rollbackFailures.Add($_.Exception.Message)
                    }
                }
                try {
                    Start-Process -FilePath (Join-Path $installPath $executableName) -WorkingDirectory $installPath
                } catch {
                    $rollbackFailures.Add($_.Exception.Message)
                }
                Add-Type -AssemblyName System.Windows.Forms
                $message = "Не удалось установить обновление: $failure"
                if ($rollbackFailures.Count -gt 0) { $message += "`r`nОшибки восстановления: " + ($rollbackFailures -join '; ') }
                [System.Windows.Forms.MessageBox]::Show($message, 'Ошибка обновления', 'OK', 'Error') | Out-Null
            }
            finally {
                Remove-Item -LiteralPath $updateRoot -Recurse -Force -ErrorAction SilentlyContinue
            }
            """.Replace("__PROCESS_ID__", processId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__UPDATE_ROOT__", updateRoot, StringComparison.Ordinal)
            .Replace("__PAYLOAD_PATH__", payloadPath, StringComparison.Ordinal)
            .Replace("__INSTALL_PATH__", targetDirectory, StringComparison.Ordinal)
            .Replace("__EXECUTABLE_NAME__", executableName, StringComparison.Ordinal);

        string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        string powershellPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = powershellPath,
            Arguments = $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedScript}",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (Process.Start(startInfo) is null)
        {
            throw new InvalidOperationException("Не удалось запустить установщик обновления.");
        }
    }

    public static void DeleteTemporaryFiles(DownloadedUpdate update)
    {
        if (Directory.Exists(update.TemporaryDirectory))
        {
            Directory.Delete(update.TemporaryDirectory, recursive: true);
        }
    }

    private static string GetAssetUrl(JsonElement assets, string assetName)
    {
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (!string.Equals(asset.GetProperty("name").GetString(), assetName, StringComparison.Ordinal))
            {
                continue;
            }

            string url = asset.GetProperty("browser_download_url").GetString()
                ?? throw new InvalidDataException($"У файла {assetName} нет URL загрузки.");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com")
            {
                throw new InvalidDataException($"Файл {assetName} опубликован по небезопасному адресу.");
            }

            return uri.AbsoluteUri;
        }

        throw new InvalidDataException($"В последнем GitHub-релизе отсутствует файл {assetName}.");
    }

    private static string EscapePowerShellLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UFARR-ProtocolWatcher", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
