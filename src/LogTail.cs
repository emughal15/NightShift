// LogTail.cs - reads the new lines a growing log file gets, without locking the file.
using System;                       // basic .NET types
using System.Collections.Generic;   // List<T>
using System.IO;                    // files
using System.Runtime.InteropServices;
using System.Text;                  // UTF-8 text decoding
using Microsoft.Win32.SafeHandles;

namespace NightShift
{
    public sealed class LogTail
    {
        public string FilePath { get; private set; }     // the log file being followed
        long pos;                                        // how far into the file we have read
        bool dropFirst;                                  // started part way into a line: skip that half line
        string partial = "";                             // a line that hasn't ended yet
        readonly Decoder decoder = Encoding.UTF8.GetDecoder();  // turns bytes into text, even when a letter is split across reads
        const long MaxRead = 4 << 20;                    // read at most 4 MB at once
        readonly bool followRotation;
        (uint volume, uint high, uint low)? fileId;

        /// backBytes = how much of the existing file to show first (0 = only lines added from now on).
        public LogTail(string path, long backBytes, bool followRotation = false)
        {
            FilePath = path;                                                             // remember the file
            this.followRotation = followRotation;
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))                    // the file is already there
                {
                    long len;
                    if (followRotation)
                    {
                        using var fs = OpenLog(path);
                        RememberFile(fs);
                        len = fs.Length;
                    }
                    else len = new FileInfo(path).Length;
                    pos = Math.Max(0, len - backBytes);                                  // start that far from the end
                    dropFirst = pos > 0;                                                 // probably in the middle of a line
                }
            }
            catch { }                                                                    // can't read it yet: start at the top later
        }

        /// The complete lines added since the last call.
        public List<string> ReadNew()
        {
            var lines = new List<string>();                                              // the result
            try
            {
                if (string.IsNullOrEmpty(FilePath) || (!followRotation && !File.Exists(FilePath))) return lines;
                using (var fs = OpenLog(FilePath))
                {
                    if (followRotation) RememberFile(fs);
                    long len = fs.Length;                                                // current size
                    if (len < pos) ResetPosition();                                      // the file got shorter: it was replaced, start over
                    if (len == pos) return lines;                                        // nothing new
                    if (len - pos > MaxRead) { ResetPosition(); pos = len - MaxRead; dropFirst = true; }  // huge jump: only read the end
                    fs.Position = pos;                                                   // go to where we stopped
                    var buf = new byte[len - pos];                                       // room for the new part
                    int n = 0;
                    while (n < buf.Length) { int r = fs.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }  // read it all
                    pos += n;                                                            // remember how far we got
                    var chars = new char[Encoding.UTF8.GetMaxCharCount(n)];
                    int count = decoder.GetChars(buf, 0, n, chars, 0);                   // bytes -> text
                    string[] parts = (partial + new string(chars, 0, count)).Split('\n'); // split into lines
                    int first = 0;
                    if (dropFirst) { first = 1; dropFirst = parts.Length == 1; }         // skip the half line at the start
                    for (int i = first; i < parts.Length - 1; i++) lines.Add(parts[i].TrimEnd('\r'));  // every finished line
                    partial = parts.Length - 1 >= first ? parts[parts.Length - 1] : "";  // keep the unfinished last line for next time
                }
            }
            catch (IOException ex)
            {
                if (followRotation && (ex is FileNotFoundException || ex is DirectoryNotFoundException))
                {
                    fileId = null;
                    ResetPosition();
                }
            }
            catch (UnauthorizedAccessException) { }                                      // no permission: show nothing
            return lines;
        }

        static FileStream OpenLog(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        void ResetPosition()
        {
            pos = 0;
            partial = "";
            dropFirst = false;
            decoder.Reset();
        }

        void RememberFile(FileStream stream)
        {
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info)) return;
            var opened = (info.Volume, info.IndexHigh, info.IndexLow);
            if (fileId.HasValue && fileId.Value != opened) ResetPosition(); // also catches replacements that already grew
            fileId = opened;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
    }
}
