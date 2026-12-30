using System;
using System.IO;
using System.Globalization;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Profiling;

namespace PiDev.WorldFlow.Terrain
{
    // Independent of dispatch tracing. Disposing an unfinished iterator also records its exit.
    public class BakeTrace : IDisposable
    {
        readonly string method;
        readonly long started;
        string result;

        public BakeTrace(string input, [CallerMemberName] string caller = "")
        {
            method = caller;
            started = System.Diagnostics.Stopwatch.GetTimestamp();
            Log($"> {caller} {input}");
        }

        public void Result(string value) => result = value;

        public void Dispose()
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Log($"< {method} {result ?? "interrupted"} elapsed={ms:F2}ms");
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        public static void Log(string message)
        {
#if UNITY_EDITOR
            if (batchDepth>0)
            {
                if (lines.Length!=0) lines.AppendLine();
                lines.Append("[C:").Append(clock.Elapsed.TotalSeconds.ToString("F3",CultureInfo.InvariantCulture))
                    .Append("][Bake] ").Append(message);
                return;
            }
#endif
            Write("[Bake] " + message);
        }

        // Scope one synchronous slice only. Never hold a batch across an iterator yield.
        [ThreadStatic] static int batchDepth;
        [ThreadStatic] static System.Text.StringBuilder lines;
        public readonly struct LogBatch : IDisposable
        {
            public void Dispose()
            {
                if (--batchDepth!=0 || lines.Length==0) return;
                string text=lines.ToString();
                lines.Clear();
                Emit(text,null,LogType.Log);
            }
        }

        public static LogBatch BatchLogs()
        {
            lines ??= new();
            ++batchDepth;
            return default;
        }

#if UNITY_EDITOR
        static readonly object fileLock = new();
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        static readonly System.Text.UTF8Encoding encoding = new(false);
        static string path;
        static bool failed;

        [UnityEditor.InitializeOnLoadMethod]
        static void Initialize()
        {
            path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "CDbg.log");
        }

        public static void Reset(string action, Component owner)
        {
            Write($"--- {action} {owner.name}#{owner.GetInstanceID()} ---", owner, reset: true);
        }
#endif

        public static void Write(string message, UnityEngine.Object context = null, LogType type = LogType.Log, bool reset = false)
        {
#if UNITY_EDITOR
            if (reset) lock (fileLock) { clock.Restart(); failed = false; }
            string seconds = reset ? "0.000" : clock.Elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture);
            message = $"[C:{seconds}]" + message;
#endif
            Emit(message,context,type);
        }

        static void Emit(string message,UnityEngine.Object context,LogType type)
        {
#if UNITY_EDITOR
            string error = null;
            lock (fileLock)
            {
                if (path != null)
                {
                    try
                    {
                        // Editors may truncate or replace the file between entries.
                        var bytes = encoding.GetBytes(message + Environment.NewLine);
                        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                            stream.Write(bytes, 0, bytes.Length);
                        failed = false;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        if (!failed) error = ex.Message;
                        failed = true;
                    }
                }
            }
            if (error != null)
                Debug.LogFormat(LogType.Error, LogOption.NoStacktrace, null, "CDbg.log write failed: {0}", error);
#endif
            Debug.LogFormat(type, LogOption.NoStacktrace, context, "{0}", message);
        }

        internal static void Warning(string message, UnityEngine.Object context = null) =>
            Write("[Warning] " + message, context, LogType.Warning);

        public static void Error(string message, UnityEngine.Object context = null) =>
            Write("[Error] " + message, context, LogType.Error);

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        public static void Memory(string stage)
        {
            const long MiB = 1024 * 1024;
            Log($"{stage} Unity allocated={Profiler.GetTotalAllocatedMemoryLong() / MiB}MiB reserved={Profiler.GetTotalReservedMemoryLong() / MiB}MiB managed={GC.GetTotalMemory(false) / MiB}MiB");
        }
    }
}
