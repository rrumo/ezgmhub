using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using EzgmHub.Models;
using NAudio.Wave;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT;

namespace EzgmHub.Services;

public sealed class RecorderMediaService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _telemetry;
    private readonly object _procLock = new();

    private bool _savingReplay;
    private bool _stoppingReplay;
    private bool _stoppingRecording;
    private Process? _recProc;
    private Process? _replayProc;
    private WasapiLoopbackCapture? _audioCapture;
    private WaveFileWriter? _audioWriter;
    private readonly object _audioLock = new();
    private string? _activeAudioWav;
    private string? _activeVideoTmp;
    private DateTime _recStartUtc;
    private string? _activeOutFile;
    private string _activeEncoder = "libx264";
    private readonly string _replayRingDir;
    private System.Threading.Timer? _statusTimer;

    public string? FfmpegPath { get; private set; }
    public string? FfprobePath { get; private set; }
    public string? LastSavedFile { get; private set; }
    public string? LastError { get; private set; }
    public bool IsRecording { get { lock (_procLock) return _recProc is { HasExited: false }; } }
    public bool IsReplayActive { get { lock (_procLock) return _replayProc is { HasExited: false }; } }

    public event Action<RecorderStatus>? StatusChanged;
    public event Action<string>? ToastRequested;

    public RecorderMediaService(ConfigService config, HardwareTelemetryService telemetry)
    {
        _config = config;
        _telemetry = telemetry;
        _replayRingDir = Path.Combine(Path.GetTempPath(), "ezgmhub", "replay_ring");
        try { Directory.CreateDirectory(_config.Current.Recorder.SaveDirectory); }
        catch (Exception ex) { AppLogger.Warn("Recorder", $"Save folder unavailable: {ex.Message}"); }
        // The buffer never survives a restart; a flag left on by a crash made the UI show replay as running.
        if (_config.Current.Recorder.InstantReplayEnabled)
            _config.Update(c => c.Recorder.InstantReplayEnabled = false);
        DetectFfmpeg();
    }

    /// <summary>App-local tools folder when writable (portable), otherwise %LOCALAPPDATA%\AYANova\tools.</summary>
    public static string PreferredToolsDirectory()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "tools");
        try
        {
            Directory.CreateDirectory(local);
            var probe = Path.Combine(local, ".write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return local;
        }
        catch
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub", "tools");
        }
    }

    public void DetectFfmpeg()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub", "tools", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
        };

        // PATH: the process copy is stale after an install, so also read the live user + machine values.
        var pathSources = new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
        };
        foreach (var src in pathSources)
        {
            foreach (var dir in (src ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try { candidates.Add(Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim()), "ffmpeg.exe")); }
                catch { }
            }
        }

        // WinGet portable installs: user scope (LocalAppData) and machine scope (elevated → Program Files).
        var wingetRoots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinGet"),
        };
        foreach (var root in wingetRoots)
        {
            try
            {
                candidates.Add(Path.Combine(root, "Links", "ffmpeg.exe"));
                var pkgDir = Path.Combine(root, "Packages");
                if (!Directory.Exists(pkgDir)) continue;
                foreach (var pkg in Directory.GetDirectories(pkgDir, "*FFmpeg*"))
                    candidates.AddRange(Directory.GetFiles(pkg, "ffmpeg.exe", SearchOption.AllDirectories));
            }
            catch { }
        }

        FfmpegPath = candidates.FirstOrDefault(File.Exists);
        if (!string.IsNullOrEmpty(FfmpegPath))
        {
            var probe = Path.Combine(Path.GetDirectoryName(FfmpegPath)!, "ffprobe.exe");
            FfprobePath = File.Exists(probe) ? probe : null;
            AppLogger.Info("Recorder", $"FFmpeg detected: {FfmpegPath}");
        }
        else
        {
            AppLogger.Warn("Recorder", "FFmpeg not found.");
        }
    }

    public RecorderStatus GetStatus() => new()
    {
        IsRecording = IsRecording,
        IsReplayActive = IsReplayActive,
        ElapsedSeconds = IsRecording ? Math.Max(0, (int)(DateTime.UtcNow - _recStartUtc).TotalSeconds) : 0,
        ActiveEncoder = _activeEncoder,
        LastSavedFile = LastSavedFile,
        LastError = LastError,
        FfmpegAvailable = !string.IsNullOrEmpty(FfmpegPath),
        FfmpegPath = FfmpegPath ?? string.Empty
    };

    private string SelectBestEncoder()
    {
        var pref = _config.Current.Recorder.EncoderPreference;
        if (pref is "amf" or "h264_amf") return "h264_amf";
        if (pref is "qsv" or "h264_qsv") return "h264_qsv";
        if (pref is "x264" or "libx264") return "libx264";

        if (_telemetry.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
            _telemetry.GpuName.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
        {
            if (ProbeEncoder("h264_amf")) return "h264_amf";
        }
        if (_telemetry.GpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            if (ProbeEncoder("h264_qsv")) return "h264_qsv";
        }
        return "libx264";
    }

    // Encoders that already passed a probe with a given ffmpeg.exe. The probe spawns FFmpeg and can take up to
    // 3.5 s, and it ran on every record / replay press, so the start of the moment being captured was lost.
    // Only successes are cached: a transient failure must not pin the CPU encoder for the rest of the run.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _encoderOk = new(StringComparer.OrdinalIgnoreCase);

    private bool ProbeEncoder(string encoder)
    {
        if (string.IsNullOrEmpty(FfmpegPath)) return false;
        string cacheKey = FfmpegPath + "|" + encoder;
        if (_encoderOk.ContainsKey(cacheKey)) return true;
        bool ok = ProbeEncoderCore(encoder);
        if (ok) _encoderOk[cacheKey] = true;
        return ok;
    }

    private bool ProbeEncoderCore(string encoder)
    {
        if (string.IsNullOrEmpty(FfmpegPath)) return false;
        try
        {
            var psi = new ProcessStartInfo(FfmpegPath,
                $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=128x128:d=0.1 -c:v {encoder} -f null -")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(3500))
            {
                try { p.Kill(true); } catch { }
                return false;
            }
            _ = errTask;
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static async Task<int> WaitProcessDrainingStderrAsync(Process p, int timeoutMs = 60000)
    {
        var errTask = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
            return -1;
        }
        try { await errTask; } catch { }
        return p.ExitCode;
    }

    public async Task<RecorderStatus> ToggleRecordingAsync()
    {
        if (IsRecording)
            return await StopRecordingAsync();
        return StartRecording();
    }

    /// <summary>
    /// Full detection crawls PATH and the WinGet package folders (recursive); doing that on every record / replay
    /// press delayed the capture start. Only search again when the known ffmpeg.exe is gone.
    /// </summary>
    private void EnsureFfmpegDetected()
    {
        if (string.IsNullOrEmpty(FfmpegPath) || !File.Exists(FfmpegPath)) DetectFfmpeg();
    }

    public RecorderStatus StartRecording(int? overrideFps = null)
    {
        EnsureFfmpegDetected();
        if (string.IsNullOrEmpty(FfmpegPath))
        {
            LastError = "FFmpeg가 설치되어 있지 않습니다. 도구 센터에서 FFmpeg를 1클릭으로 설치하세요.";
            ToastRequested?.Invoke("FFmpeg 설치 필요 (도구 센터)");
            return GetStatus();
        }

        lock (_procLock)
        {
            if (_recProc != null || _stoppingRecording) return GetStatus();
            LastError = null;
            _activeEncoder = SelectBestEncoder();

            var recCfg = _config.Current.Recorder;
            int fps = overrideFps ?? Math.Clamp(recCfg.VideoFps, 15, 120);
            string gameFolder = SanitizeFolderName(_telemetry.Latest.ForegroundProcess);
            string outDir = Path.Combine(recCfg.SaveDirectory, gameFolder);
            Directory.CreateDirectory(outDir);
            string outFile = Path.Combine(outDir, $"Rec_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4");
            _activeOutFile = outFile;

            string? wavPath = null;
            bool useAudio = recCfg.RecordSystemAudio && TryStartSystemAudioCapture(out wavPath);
            _activeAudioWav = useAudio ? wavPath : null;
            _activeVideoTmp = useAudio ? Path.Combine(Path.GetTempPath(), "ezgmhub", $"vid_{Guid.NewGuid():N}.mp4") : null;
            if (_activeVideoTmp != null) Directory.CreateDirectory(Path.GetDirectoryName(_activeVideoTmp)!);

            string videoTarget = _activeVideoTmp ?? outFile;
            string args = BuildRecordArgs(fps, recCfg.BitrateMbps, _activeEncoder, recCfg.CaptureMethod, videoTarget);
            try
            {
                var psi = new ProcessStartInfo(FfmpegPath, args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardError = true
                };
                _recProc = Process.Start(psi);
                if (_recProc == null)
                {
                    StopSystemAudioCapture();
                    // The paths stayed set, so the shutdown stop toasted "could not save" for a recording that
                    // never started, and the temp WAV was left behind.
                    DeleteQuietly(_activeAudioWav);
                    _activeOutFile = _activeVideoTmp = _activeAudioWav = null;
                    LastError = "FFmpeg 프로세스를 시작할 수 없습니다.";
                    return GetStatus();
                }

                // FFmpeg can die on its own (encoder refused, display mode change). Without this the audio
                // capture kept writing a temp WAV forever and the half-written video was never saved.
                var started = _recProc;
                started.Exited += (_, _) => _ = Task.Run(() => OnRecorderExitedAsync(started));
                started.EnableRaisingEvents = true;
                _recProc.BeginErrorReadLine();
                _recStartUtc = DateTime.UtcNow;
                _statusTimer ??= new System.Threading.Timer(_ => StatusChanged?.Invoke(GetStatus()), null, 500, 1000);
                AppLogger.Info("Recorder", $"Started recording: encoder={_activeEncoder}, audio={useAudio}, out={outFile}");
                ToastRequested?.Invoke($"녹화 시작 ({_activeEncoder})");
            }
            catch (Exception ex)
            {
                StopSystemAudioCapture();
                _recProc = null;
                DeleteQuietly(_activeAudioWav);
                _activeOutFile = _activeVideoTmp = _activeAudioWav = null;
                LastError = ex.Message;
                AppLogger.Error("Recorder", "StartRecording failed", ex);
            }
        }

        StatusChanged?.Invoke(GetStatus());
        return GetStatus();
    }

    private static bool HasContent(string? path, long minBytes = 0)
    {
        try { return path != null && new FileInfo(path).Length > minBytes; }
        catch { return false; }
    }

    private static void DeleteQuietly(string? path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
    }

    private async Task OnRecorderExitedAsync(Process proc)
    {
        try
        {
            bool stillOurs;
            lock (_procLock) stillOurs = ReferenceEquals(_recProc, proc);
            if (!stillOurs) return; // stopped on purpose; StopRecordingAsync owns the cleanup
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            AppLogger.Warn("Recorder", $"FFmpeg exited during recording (code {code})");
            LastError = $"녹화가 중단되었습니다 (FFmpeg 종료 코드 {code})";
            ToastRequested?.Invoke("녹화가 중단되었습니다");
            await StopRecordingCoreAsync(proc);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recorder", $"Recorder exit cleanup failed: {ex.Message}");
        }
    }

    public Task<RecorderStatus> StopRecordingAsync() => StopRecordingCoreAsync(null);

    private async Task<RecorderStatus> StopRecordingCoreAsync(Process? expected)
    {
        lock (_procLock)
        {
            if (_stoppingRecording || _recProc == null || (expected != null && !ReferenceEquals(expected, _recProc))) return GetStatus();
            _stoppingRecording = true;
        }
        try { return await FinishRecordingAsync(); }
        finally { lock (_procLock) _stoppingRecording = false; }
    }

    private async Task<RecorderStatus> FinishRecordingAsync()
    {
        Process? proc;
        string? outFile;
        string? videoTmp;
        string? audioWav;
        lock (_procLock)
        {
            proc = _recProc;
            _recProc = null;
            outFile = _activeOutFile;
            _activeOutFile = null;
            videoTmp = _activeVideoTmp;
            _activeVideoTmp = null;
            audioWav = _activeAudioWav;
            _activeAudioWav = null;
        }

        StopSystemAudioCapture();

        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    await proc.StandardInput.WriteLineAsync("q");
                    await proc.StandardInput.FlushAsync();
                    using var cts = new CancellationTokenSource(5000);
                    try { await proc.WaitForExitAsync(cts.Token); } catch { }
                    if (!proc.HasExited) proc.Kill(true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Recorder", $"StopRecording graceful wait warning: {ex.Message}");
            }
            finally
            {
                proc.Dispose();
            }
        }

        bool saved = videoTmp == null;
        if (!string.IsNullOrEmpty(videoTmp) && HasContent(videoTmp) && !string.IsNullOrEmpty(outFile))
        {
            bool muxed = false;
            if (HasContent(audioWav, 4096) && !string.IsNullOrEmpty(FfmpegPath))
            {
                try
                {
                    var muxPsi = new ProcessStartInfo(FfmpegPath,
                        $"-y -i \"{videoTmp}\" -i \"{audioWav}\" -c:v copy -c:a aac -b:a 192k -shortest -movflags +faststart \"{outFile}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardError = true
                    };
                    using var muxProc = Process.Start(muxPsi);
                    if (muxProc != null)
                    {
                        int muxCode = await WaitProcessDrainingStderrAsync(muxProc, 120000);
                        muxed = muxCode == 0 && HasContent(outFile);
                    }
                }
                catch { muxed = false; }
            }

            if (muxed)
            {
                saved = true;
                DeleteQuietly(videoTmp);
                DeleteQuietly(audioWav);
            }
            else
            {
                // A full or disconnected destination must not cost the user the source recording.
                try
                {
                    File.Move(videoTmp, outFile, overwrite: true);
                    saved = true;
                }
                catch (Exception ex)
                {
                    LastError = $"녹화 원본 위치: {videoTmp}";
                    AppLogger.Warn("Recorder", $"Moving the recording failed; kept {videoTmp}: {ex.Message}");
                }
                if (HasContent(audioWav, 4096))
                {
                    if (saved) LastError = $"오디오 합치기 실패. 원본 위치: {audioWav}";
                    AppLogger.Warn("Recorder", $"Kept unmixed audio: {audioWav}");
                }
                else DeleteQuietly(audioWav);
            }
        }

        if (saved && !string.IsNullOrEmpty(outFile) && HasContent(outFile))
        {
            LastSavedFile = outFile;
            ToastRequested?.Invoke(LastError ?? "영상 녹화 저장 완료");
        }
        else if (!string.IsNullOrEmpty(outFile))
        {
            // Nothing was written (FFmpeg failed at once): say so instead of staying silent.
            LastError ??= "녹화 파일을 저장하지 못했습니다";
            ToastRequested?.Invoke(LastError);
        }

        lock (_procLock)
        {
            if (!IsRecording && !IsReplayActive)
            {
                _statusTimer?.Dispose();
                _statusTimer = null;
            }
        }

        StatusChanged?.Invoke(GetStatus());
        return GetStatus();
    }

    private bool TryStartSystemAudioCapture(out string wavPath)
    {
        wavPath = Path.Combine(Path.GetTempPath(), "ezgmhub", $"aud_{Guid.NewGuid():N}.wav");
        WasapiLoopbackCapture? cap = null;
        WaveFileWriter? writer = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(wavPath)!);
            StopSystemAudioCapture(); // never leave an earlier capture running unreferenced
            cap = new WasapiLoopbackCapture();
            writer = new WaveFileWriter(wavPath, cap.WaveFormat);
            cap.DataAvailable += (_, a) =>
            {
                lock (_audioLock)
                {
                    if (ReferenceEquals(_audioCapture, cap))
                        try { writer.Write(a.Buffer, 0, a.BytesRecorded); } catch { }
                }
            };
            cap.RecordingStopped += (_, _) => StopSystemAudioCapture(cap);
            cap.StartRecording();
            lock (_audioLock)
            {
                _audioCapture = cap;
                _audioWriter = writer;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recorder", $"WASAPI loopback unavailable (video-only fallback): {ex.Message}");
            StopSystemAudioCapture();
            // Not yet handed to the fields when StartRecording threw: release the device and the WAV file handle.
            try { writer?.Dispose(); } catch { }
            try { cap?.Dispose(); } catch { }
            try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
            return false;
        }
    }

    private void StopSystemAudioCapture(WasapiLoopbackCapture? expected = null)
    {
        WasapiLoopbackCapture? cap;
        WaveFileWriter? writer;
        lock (_audioLock)
        {
            if (expected != null && !ReferenceEquals(expected, _audioCapture)) return;
            cap = _audioCapture;
            writer = _audioWriter;
            _audioCapture = null;
            _audioWriter = null;
        }
        try { cap?.StopRecording(); } catch { }
        try { writer?.Dispose(); } catch { }
        try { cap?.Dispose(); } catch { }
    }

    public async Task<string?> SaveRecapPngAsync(string base64DataUrl, string fileName)
    {
        try
        {
            string b64 = base64DataUrl.Contains(',') ? base64DataUrl[(base64DataUrl.IndexOf(',') + 1)..] : base64DataUrl;
            byte[] bytes = Convert.FromBase64String(b64);
            string outDir = Path.Combine(_config.Current.Recorder.SaveDirectory, "Recap");
            Directory.CreateDirectory(outDir);
            string safeName = string.IsNullOrWhiteSpace(fileName) ? $"Recap_{DateTime.Now:yyyyMMdd_HHmmss}.png" : fileName;
            string fullPath = Path.Combine(outDir, safeName);
            await File.WriteAllBytesAsync(fullPath, bytes);
            LastSavedFile = fullPath;
            ToastRequested?.Invoke("콘솔 회고 카드 이미지가 저장되었습니다");
            return fullPath;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Recorder", "SaveRecapPngAsync failed", ex);
            return null;
        }
    }

    public RecorderStatus StartInstantReplayBuffer()
    {
        EnsureFfmpegDetected();
        if (string.IsNullOrEmpty(FfmpegPath))
        {
            LastError = "FFmpeg가 필요합니다.";
            return GetStatus();
        }

        lock (_procLock)
        {
            if (_replayProc != null || _stoppingReplay || _savingReplay) return GetStatus();
            try
            {
                if (Directory.Exists(_replayRingDir))
                    Directory.Delete(_replayRingDir, true);
            }
            catch (Exception ex)
            {
                LastError = $"리플레이 버퍼를 초기화하지 못했습니다 ({ex.Message})";
                return GetStatus();
            }
            Directory.CreateDirectory(_replayRingDir);
            LastError = null;

            _activeEncoder = SelectBestEncoder();
            var recCfg = _config.Current.Recorder;
            int segCount = Math.Max(4, (int)Math.Ceiling(recCfg.ReplayDurationSeconds / 3.0) + 2);
            string segPattern = Path.Combine(_replayRingDir, "seg_%03d.ts");
            string vCodecArgs = GetEncoderFlags(_activeEncoder, recCfg.BitrateMbps, recCfg.CaptureMethod == "ddagrab");
            int replayFps = Math.Clamp(recCfg.VideoFps, 15, 60);
            string inputArgs = BuildVideoInputArgs(replayFps, recCfg.CaptureMethod);

            // The segmenter can only cut on a keyframe. With the encoders' default GOP (250 frames for x264, longer
            // for AMF) segments ran 5-10 s, so "save the last 30 s" packaged a minute or more. One GOP per segment.
            string args = $"-y {inputArgs} {vCodecArgs} -g {replayFps * 3} -f segment -segment_time 3 -segment_wrap {segCount} -reset_timestamps 1 \"{segPattern}\"";
            try
            {
                var psi = new ProcessStartInfo(FfmpegPath, args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardError = true
                };
                _replayProc = Process.Start(psi);
                if (_replayProc == null)
                {
                    // Used to save "enabled" and toast "대기 중" even though nothing was buffering.
                    LastError = "FFmpeg 프로세스를 시작할 수 없습니다.";
                }
                else
                {
                    // FFmpeg dies when the display mode changes (the optimizer switches refresh rate / resolution
                    // as a game starts); the buffer then stopped silently while the setting still said "on".
                    var startedReplay = _replayProc;
                    startedReplay.Exited += (_, _) => _ = Task.Run(() => OnReplayExitedAsync(startedReplay));
                    startedReplay.EnableRaisingEvents = true;
                    _replayProc.BeginErrorReadLine();
                    _config.Update(c => c.Recorder.InstantReplayEnabled = true);
                    ToastRequested?.Invoke($"즉시 리플레이 대기 중 ({recCfg.ReplayDurationSeconds}초)");
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                ToastRequested?.Invoke("즉시 리플레이를 시작하지 못했습니다");
            }
        }
        StatusChanged?.Invoke(GetStatus());
        return GetStatus();
    }

    private async Task OnReplayExitedAsync(Process proc)
    {
        try
        {
            bool stillOurs;
            lock (_procLock) stillOurs = ReferenceEquals(_replayProc, proc);
            if (!stillOurs) return; // stopped on purpose
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            AppLogger.Warn("Recorder", $"FFmpeg exited while buffering instant replay (code {code})");
            LastError = $"즉시 리플레이가 중단되었습니다 (FFmpeg 종료 코드 {code})";
            ToastRequested?.Invoke("즉시 리플레이가 중단되었습니다");
            await StopReplayCoreAsync(proc);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recorder", $"Replay exit cleanup failed: {ex.Message}");
        }
    }

    public Task<RecorderStatus> StopInstantReplayBufferAsync() => StopReplayCoreAsync(null);

    private async Task<RecorderStatus> StopReplayCoreAsync(Process? expected)
    {
        lock (_procLock)
        {
            if (_stoppingReplay || _replayProc == null || (expected != null && !ReferenceEquals(expected, _replayProc))) return GetStatus();
            _stoppingReplay = true;
        }
        try { return await FinishReplayAsync(); }
        finally { lock (_procLock) _stoppingReplay = false; }
    }

    private async Task<RecorderStatus> FinishReplayAsync()
    {
        Process? proc;
        lock (_procLock)
        {
            proc = _replayProc;
            _replayProc = null;
        }
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    await proc.StandardInput.WriteLineAsync("q");
                    using var cts = new CancellationTokenSource(3000);
                    try { await proc.WaitForExitAsync(cts.Token); } catch { }
                    if (!proc.HasExited) proc.Kill(true);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
        _config.Update(c => c.Recorder.InstantReplayEnabled = false);
        lock (_procLock)
        {
            if (!IsRecording && !IsReplayActive)
            {
                _statusTimer?.Dispose();
                _statusTimer = null;
            }
        }
        StatusChanged?.Invoke(GetStatus());
        return GetStatus();
    }

    public async Task<string?> SaveInstantReplayAsync()
    {
        if (string.IsNullOrEmpty(FfmpegPath) || !Directory.Exists(_replayRingDir))
        {
            ToastRequested?.Invoke("리플레이 버퍼가 비어 있습니다");
            return null;
        }
        // The ring folder outlives the buffer: saving now would package a clip from whenever it last ran
        // and call it "the last N seconds".
        if (!IsReplayActive)
        {
            ToastRequested?.Invoke("즉시 리플레이가 꺼져 있습니다");
            return null;
        }

        lock (_procLock)
        {
            if (_savingReplay || !IsReplayActive) return null;
            _savingReplay = true;
        }
        try
        {
            int maxSegs = Math.Max(2, (int)Math.Ceiling(_config.Current.Recorder.ReplayDurationSeconds / 3.0));
            var segs = Directory.GetFiles(_replayRingDir, "seg_*.ts")
                .Select(f => new FileInfo(f))
                .Where(fi => fi.Length > 1024 && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalMilliseconds >= 600)
                .OrderBy(fi => fi.LastWriteTimeUtc)
                .TakeLast(maxSegs)
                .ToList();

            if (segs.Count == 0)
            {
                ToastRequested?.Invoke("저장할 리플레이 클립이 아직 없습니다");
                return null;
            }

            string listTxt = Path.Combine(_replayRingDir, "concat.txt");
            var sb = new StringBuilder();
            foreach (var s in segs)
                sb.AppendLine($"file '{s.FullName.Replace("'", "'\\''")}'");
            // FFmpeg concat treats a UTF-8 BOM as part of its first directive.
            await File.WriteAllTextAsync(listTxt, sb.ToString(), new UTF8Encoding(false));

            string gameFolder = SanitizeFolderName(_telemetry.Latest.ForegroundProcess);
            string outDir = Path.Combine(_config.Current.Recorder.SaveDirectory, gameFolder);
            Directory.CreateDirectory(outDir);
            string outFile = Path.Combine(outDir, $"Replay_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4");

            var psi = new ProcessStartInfo(FfmpegPath,
                $"-y -f concat -safe 0 -i \"{listTxt}\" -c copy -movflags +faststart \"{outFile}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p != null && await WaitProcessDrainingStderrAsync(p, 45000) == 0 && HasContent(outFile))
            {
                LastSavedFile = outFile;
                ToastRequested?.Invoke($"최근 {_config.Current.Recorder.ReplayDurationSeconds}초 리플레이 저장됨");
                StatusChanged?.Invoke(GetStatus());
                return outFile;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Recorder", "SaveInstantReplayAsync failed", ex);
        }
        finally { lock (_procLock) _savingReplay = false; }
        LastError = "리플레이 저장에 실패했습니다";
        ToastRequested?.Invoke(LastError);
        return null;
    }

    public string? TakeScreenshot(string? explicitOutPath = null)
    {
        try
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }

            string outFile;
            if (!string.IsNullOrWhiteSpace(explicitOutPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(explicitOutPath)!);
                outFile = explicitOutPath;
            }
            else
            {
                string gameFolder = SanitizeFolderName(_telemetry.Latest.ForegroundProcess);
                string outDir = Path.Combine(_config.Current.Recorder.SaveDirectory, gameFolder);
                Directory.CreateDirectory(outDir);
                outFile = Path.Combine(outDir, $"Shot_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            }

            bmp.Save(outFile, ImageFormat.Png);
            LastSavedFile = outFile;
            ToastRequested?.Invoke("스크린샷 저장 완료");
            StatusChanged?.Invoke(GetStatus());
            return outFile;
        }
        catch (System.ComponentModel.Win32Exception wex) when (wex.NativeErrorCode is 5 or 6)
        {
            AppLogger.Info("Recorder", $"TakeScreenshot skipped (interactive desktop unavailable, win32={wex.NativeErrorCode})");
            return null;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Recorder", "TakeScreenshot failed", ex);
            LastError = $"스크린샷을 저장하지 못했습니다 ({ex.Message})";
            ToastRequested?.Invoke("스크린샷을 저장하지 못했습니다"); // the button press gave no feedback at all
            return null;
        }
    }

    public List<MediaItem> ListGallery()
    {
        var root = _config.Current.Recorder.SaveDirectory;
        if (!Directory.Exists(root)) return [];

        var items = new List<MediaItem>();
        // One unreadable sub-folder used to throw out of the whole listing (and the RPC with it).
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = System.IO.FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(root, "*.*", opts))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".mp4" or ".mkv")) continue;

            var fi = new FileInfo(file);
            if (!fi.Exists) continue; // deleted while we were listing
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            var parts = rel.Split('/');
            string folder = parts.Length > 1 ? parts[0] : "일반";

            items.Add(new MediaItem
            {
                Id = Convert.ToBase64String(Encoding.UTF8.GetBytes(file)),
                FileName = fi.Name,
                FullPath = fi.FullName,
                MediaUrl = "https://media.local/" + string.Join("/", rel.Split('/').Select(Uri.EscapeDataString)),
                Type = ext is ".mp4" or ".mkv" ? "video" : "image",
                GameFolder = folder,
                SizeBytes = fi.Length,
                CreatedAtIso = fi.CreationTimeUtc.ToString("O")
            });
        }

        return items.OrderByDescending(i => i.CreatedAtIso).ToList();
    }

    public async Task<bool> ShareFilesAsync(string[] paths, IntPtr ownerHwnd, bool preferQuickShare)
    {
        var validPaths = paths.Where(File.Exists).ToArray();
        if (validPaths.Length == 0) return false;

        if (preferQuickShare)
        {
            var qsExe = FindGoogleQuickShareExe();
            if (qsExe != null)
            {
                try
                {
                    var argStr = string.Join(" ", validPaths.Select(p => $"\"{p}\""));
                    using var qs = Process.Start(new ProcessStartInfo(qsExe, argStr) { UseShellExecute = true });
                    return true;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("QuickShare", $"Direct launch failed, falling back to Windows Share: {ex.Message}");
                }
            }
        }

        if (ownerHwnd == IntPtr.Zero)
        {
            RevealInExplorer(validPaths[0]);
            return false;
        }

        try
        {
            var files = new List<IStorageItem>();
            foreach (var p in validPaths)
                files.Add(await StorageFile.GetFileFromPathAsync(p));

            void ShowShareOnSta()
            {
                var interop = DataTransferManager.As<IDataTransferManagerInterop>();
                Guid iid = typeof(DataTransferManager).GUID;
                IntPtr dtmPtr = interop.GetForWindow(ownerHwnd, ref iid);
                var dtm = DataTransferManager.FromAbi(dtmPtr);

                void Handler(DataTransferManager sender, DataRequestedEventArgs args)
                {
                    args.Request.Data.Properties.Title = validPaths.Length == 1
                        ? Path.GetFileName(validPaths[0])
                        : $"AYANova 미디어 {validPaths.Length}개";
                    args.Request.Data.Properties.Description = "AYANova에서 빠른 공유";
                    args.Request.Data.SetStorageItems(files);
                    dtm.DataRequested -= Handler;
                }

                dtm.DataRequested += Handler;
                interop.ShowShareUIForWindow(ownerHwnd);
            }

            if (System.Windows.Application.Current?.Dispatcher != null)
                System.Windows.Application.Current.Dispatcher.Invoke(ShowShareOnSta);
            else
                ShowShareOnSta();

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Share", $"Windows Share UI failed: {ex.Message}");
            RevealInExplorer(validPaths[0]);
            return false;
        }
    }

    public bool CopyImageToClipboard(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            void DoCopy()
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg")
                {
                    using var bmp = new Bitmap(path);
                    System.Windows.Forms.Clipboard.SetImage(bmp);
                }
                else
                {
                    var sc = new System.Collections.Specialized.StringCollection { path };
                    System.Windows.Forms.Clipboard.SetFileDropList(sc);
                }
            }

            if (System.Windows.Application.Current?.Dispatcher != null)
                System.Windows.Application.Current.Dispatcher.Invoke(DoCopy);
            else
                DoCopy();

            ToastRequested?.Invoke("클립보드에 복사되었습니다");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Clipboard", $"CopyImageToClipboard failed: {ex.Message}");
            return false;
        }
    }

    public bool RevealInExplorer(string path)
    {
        try
        {
            ProcessStartInfo? psi = null;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                psi = new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true };
            else if (Directory.Exists(_config.Current.Recorder.SaveDirectory))
                psi = new ProcessStartInfo("explorer.exe", $"\"{_config.Current.Recorder.SaveDirectory}\"") { UseShellExecute = true };
            if (psi == null) return false;
            using var p = Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recorder", $"RevealInExplorer failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>True when <paramref name="path"/> is a file inside the capture folder.</summary>
    private bool IsInSaveDirectory(string path)
    {
        try
        {
            var root = Path.GetFullPath(_config.Current.Recorder.SaveDirectory).TrimEnd('\\') + "\\";
            return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public bool DeleteMedia(string[] paths)
    {
        bool any = false;
        foreach (var p in paths)
        {
            try
            {
                // The gallery only lists the capture folder; never let the RPC recycle arbitrary files.
                if (!IsInSaveDirectory(p))
                {
                    AppLogger.Warn("Recorder", $"DeleteMedia refused a path outside the capture folder: {p}");
                    continue;
                }
                if (File.Exists(p))
                {
                    // Recycle Bin, not permanent: one tap on a touchscreen should be recoverable.
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    any = true;
                }
            }
            catch { }
        }
        return any;
    }

    public async Task<bool> VerifyMp4WithFfprobeAsync(string mp4Path)
    {
        if (!File.Exists(mp4Path) || new FileInfo(mp4Path).Length < 4096) return false;
        if (string.IsNullOrEmpty(FfprobePath)) return true;
        try
        {
            var psi = new ProcessStartInfo(FfprobePath,
                $"-v error -show_entries stream=codec_name,width,height -of default=noprint_wrappers=1 \"{mp4Path}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            var outStr = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return p.ExitCode == 0 && outStr.Contains("codec_name=");
        }
        catch { return false; }
    }

    private string BuildRecordArgs(int fps, int bitrateMbps, string encoder, string captureMethod, string outFile)
    {
        string inputArgs = BuildVideoInputArgs(fps, captureMethod);
        string vFlags = GetEncoderFlags(encoder, bitrateMbps, captureMethod == "ddagrab");
        return $"-y {inputArgs} {vFlags} -movflags +faststart \"{outFile}\"";
    }

    private static string BuildVideoInputArgs(int fps, string captureMethod = "gdigrab")
    {
        if (captureMethod == "ddagrab")
            return $"-f lavfi -i ddagrab=framerate={fps}:draw_mouse=1";
        return $"-f gdigrab -framerate {fps} -draw_mouse 1 -i desktop";
    }

    private static string GetEncoderFlags(string encoder, int bitrateMbps, bool fromDdaGrab = false)
    {
        int kbps = Math.Clamp(bitrateMbps, 4, 50) * 1000;
        string pre = fromDdaGrab ? "hwdownload,format=bgra," : "";
        return encoder switch
        {
            "h264_amf" => $"-vf \"{pre}scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p\" -c:v h264_amf -quality speed -rc cbr -b:v {kbps}k",
            "h264_qsv" => $"-vf \"{pre}scale=trunc(iw/2)*2:trunc(ih/2)*2,format=nv12\" -c:v h264_qsv -preset veryfast -b:v {kbps}k",
            _ => $"-vf \"{pre}scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p\" -c:v libx264 -preset ultrafast -crf 22"
        };
    }

    public async Task<bool> RunSyntheticEncodeSmokeTestAsync(string outFile)
    {
        DetectFfmpeg();
        if (string.IsNullOrEmpty(FfmpegPath)) return false;
        string enc = SelectBestEncoder();
        string vFlags = GetEncoderFlags(enc, 8);
        var psi = new ProcessStartInfo(FfmpegPath,
            $"-y -f lavfi -i testsrc2=size=1280x720:rate=30 -t 1.2 {vFlags} -movflags +faststart \"{outFile}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi);
        if (p == null) return false;
        int code = await WaitProcessDrainingStderrAsync(p, 30000);
        return code == 0 && await VerifyMp4WithFfprobeAsync(outFile);
    }

    private static string? FindGoogleQuickShareExe()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Nearby", "nearby_share.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Google", "Nearby", "nearby_share.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            name.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ezgmhub", StringComparison.OrdinalIgnoreCase))
            return "일반";
        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');
        return name;
    }

    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow([In] IntPtr appWindow, [In] ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    public void Dispose()
    {
        _statusTimer?.Dispose();
        _statusTimer = null;
        // Dispose runs on the UI thread. Blocking it on these async methods deadlocked exit while recording
        // (their awaits wanted to resume on the blocked UI thread), so run them on the pool with a time limit.
        try { Task.Run(StopRecordingAsync).Wait(TimeSpan.FromSeconds(15)); } catch { }
        try { Task.Run(StopInstantReplayBufferAsync).Wait(TimeSpan.FromSeconds(6)); } catch { }
    }
}
