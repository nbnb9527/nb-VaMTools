// AudioExtractor.cs - Extract audio segment from video using FFmpeg
// Usage: AudioExtractor.exe <video_path> <start_ms> <end_ms> <output_wav_path>
// Returns: 0 on success, non-zero on failure
//
// Compile: csc /out:AudioExtractor.exe AudioExtractor.cs

using System;
using System.Diagnostics;
using System.IO;

class AudioExtractor
{
    static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("Usage: AudioExtractor.exe <video_path> <start_ms> <end_ms> <output_wav_path>");
            Console.Error.WriteLine("  video_path   : Full path to the video file");
            Console.Error.WriteLine("  start_ms     : Start time in milliseconds");
            Console.Error.WriteLine("  end_ms       : End time in milliseconds");
            Console.Error.WriteLine("  output_wav   : Output WAV file path");
            return 1;
        }

        string videoPath = args[0];
        string startMsStr = args[1];
        string endMsStr = args[2];
        string outputPath = args[3];

        // Validate input
        if (!File.Exists(videoPath))
        {
            Console.Error.WriteLine("ERROR: Video file not found: " + videoPath);
            return 2;
        }

        long startMs, endMs;
        if (!long.TryParse(startMsStr, out startMs) || !long.TryParse(endMsStr, out endMs))
        {
            Console.Error.WriteLine("ERROR: Invalid time values. Must be integers (milliseconds).");
            return 3;
        }

        if (endMs <= startMs)
        {
            Console.Error.WriteLine("ERROR: end_ms must be greater than start_ms");
            return 4;
        }

        // Ensure output directory exists
        string outputDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
        {
            try { Directory.CreateDirectory(outputDir); }
            catch (Exception e)
            {
                Console.Error.WriteLine("ERROR: Cannot create output directory: " + e.Message);
                return 5;
            }
        }

        // Convert ms to seconds for FFmpeg
        double startSec = startMs / 1000.0;
        double durationSec = (endMs - startMs) / 1000.0;

        // Build FFmpeg command
        // -ss before -i for fast seek, -t for duration, -vn no video, pcm_s16le for WAV
        string ffmpegArgs = string.Format(
            "-y -ss {0:F3} -i \"{1}\" -t {2:F3} -vn -acodec pcm_s16le -ar 44100 -ac 2 \"{3}\"",
            startSec, videoPath, durationSec, outputPath);

        Console.WriteLine("Extracting audio:");
        Console.WriteLine("  Video: " + videoPath);
        Console.WriteLine("  Range: " + startMs + "ms - " + endMs + "ms (" + durationSec.ToString("F1") + "s)");
        Console.WriteLine("  Output: " + outputPath);

        // Find FFmpeg
        string ffmpegPath = FindFFmpeg();
        if (string.IsNullOrEmpty(ffmpegPath))
        {
            Console.Error.WriteLine("ERROR: FFmpeg not found. Please install FFmpeg and add to PATH.");
            Console.Error.WriteLine("  Download: https://ffmpeg.org/download.html");
            return 6;
        }

        Console.WriteLine("  FFmpeg: " + ffmpegPath);

        // Run FFmpeg
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = ffmpegPath;
            psi.Arguments = ffmpegArgs;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            Process proc = Process.Start(psi);
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();

            if (proc.ExitCode != 0)
            {
                Console.Error.WriteLine("ERROR: FFmpeg failed with exit code " + proc.ExitCode);
                if (!string.IsNullOrEmpty(stderr))
                    Console.Error.WriteLine(stderr);
                return 7;
            }

            // Verify output
            if (!File.Exists(outputPath))
            {
                Console.Error.WriteLine("ERROR: Output file was not created");
                return 8;
            }

            FileInfo fi = new FileInfo(outputPath);
            Console.WriteLine("SUCCESS: Audio extracted (" + (fi.Length / 1024) + " KB)");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("ERROR: " + e.Message);
            return 9;
        }
    }

    static string FindFFmpeg()
    {
        // Check PATH
        string pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVar))
        {
            string[] paths = pathVar.Split(Path.PathSeparator);
            foreach (string p in paths)
            {
                string candidate = Path.Combine(p.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        // Check common locations
        string[] commonPaths = new string[]
        {
            @"C:\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"ffmpeg\bin\ffmpeg.exe")
        };

        foreach (string p in commonPaths)
        {
            if (File.Exists(p)) return p;
        }

        // Try just "ffmpeg" (might be in PATH but not found above)
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("ffmpeg", "-version");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            Process proc = Process.Start(psi);
            proc.WaitForExit(3000);
            if (proc.HasExited && proc.ExitCode == 0) return "ffmpeg";
        }
        catch { }

        return null;
    }
}
