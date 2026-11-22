using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ClothingFitPreview
{
    // OPENFILENAME contains pointers, not embedded managed StringBuilder objects.
    // Explicit buffers work with the game's old Mono marshaller as well as CLR.
    internal static class TexturePaintFileDialog
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct OpenFileName
        {
            internal int Size;
            internal IntPtr Owner, Instance, Filter, CustomFilter;
            internal int MaxCustomFilter, FilterIndex;
            internal IntPtr File;
            internal int MaxFile;
            internal IntPtr FileTitle;
            internal int MaxFileTitle;
            internal IntPtr InitialDirectory, Title;
            internal int Flags;
            internal short FileOffset, ExtensionOffset;
            internal IntPtr DefaultExtension, CustomData, Hook, TemplateName, Reserved;
            internal int ReservedInt, FlagsEx;
        }

        internal sealed class NativeRequest : IDisposable
        {
            internal const int FileCapacity = 32768;
            internal OpenFileName Data;
            private readonly List<IntPtr> allocations = new List<IntPtr>();
            internal NativeRequest(bool save, string directory, string suggested, string filter, string extension, IntPtr owner)
            {
                try
                {
                    Data.Size = Marshal.SizeOf(typeof(OpenFileName)); Data.Owner = owner;
                    Data.Filter = Text(filter); Data.FilterIndex = 1;
                    Data.File = Allocate(FileCapacity * 2); Data.MaxFile = FileCapacity;
                    var buffer = new char[FileCapacity];
                    string name = suggested ?? "";
                    if (name.Length >= FileCapacity) throw new ArgumentException("The suggested filename is too long.");
                    name.CopyTo(0, buffer, 0, name.Length); Marshal.Copy(buffer, 0, Data.File, buffer.Length);
                    Data.InitialDirectory = Text(directory);
                    Data.Title = Text(save ? "Save texture edits or image" : "Load texture edits");
                    Data.DefaultExtension = Text(extension);
                    Data.Flags = 0x00080000 | 0x00000008 | 0x00000800 | (save ? 0x00000002 : 0x00001000);
                }
                catch { Dispose(); throw; }
            }
            private IntPtr Allocate(int bytes)
            {
                IntPtr memory = Marshal.AllocHGlobal(bytes); allocations.Add(memory); return memory;
            }
            private IntPtr Text(string value)
            {
                if (value == null) return IntPtr.Zero;
                char[] chars = (value + "\0").ToCharArray(); IntPtr memory = Allocate(chars.Length * 2);
                Marshal.Copy(chars, 0, memory, chars.Length); return memory;
            }
            internal string SelectedPath()
            {
                if (Data.File == IntPtr.Zero) throw new ObjectDisposedException("NativeRequest");
                var chars = new char[FileCapacity]; Marshal.Copy(Data.File, chars, 0, chars.Length);
                int end = Array.IndexOf(chars, '\0');
                if (end < 0) throw new IOException("The file dialog returned an invalid filename.");
                return new string(chars, 0, end);
            }
            public void Dispose()
            {
                foreach (IntPtr memory in allocations) Marshal.FreeHGlobal(memory);
                allocations.Clear(); Data.File = IntPtr.Zero;
            }
        }

        [DllImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSaveFileName(ref OpenFileName dialog);
        [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetOpenFileName(ref OpenFileName dialog);
        [DllImport("comdlg32.dll")] private static extern int CommDlgExtendedError();
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BrowseInfo
        {
            internal IntPtr Owner, Root, DisplayName;
            internal string Title;
            internal uint Flags;
            internal IntPtr Callback, State;
            internal int Image;
        }

        [DllImport("shell32.dll", EntryPoint = "SHBrowseForFolderW", CharSet = CharSet.Unicode)]
        private static extern IntPtr BrowseForFolder(ref BrowseInfo info);
        [DllImport("shell32.dll", EntryPoint = "SHGetPathFromIDListW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PathFromItem(IntPtr item, IntPtr path);

        internal static string ChooseFolder(string title)
        {
            IntPtr buffer = Marshal.AllocCoTaskMem(NativeRequest.FileCapacity * 2);
            IntPtr item = IntPtr.Zero;
            try
            {
                var info = new BrowseInfo { Owner = GetActiveWindow(), DisplayName = buffer, Title = title, Flags = 1 };
                item = BrowseForFolder(ref info);
                if (item == IntPtr.Zero) return null;
                if (!PathFromItem(item, buffer)) throw new IOException("Choose a folder on this computer or a network drive.");
                return Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item);
                Marshal.FreeCoTaskMem(buffer);
            }
        }

        internal static string Choose(bool save, string directory, string suggested, string filter, string extension)
        {
            using (var request = new NativeRequest(save, directory, suggested, filter, extension, GetActiveWindow()))
            {
                bool result = save ? GetSaveFileName(ref request.Data) : GetOpenFileName(ref request.Data);
                if (!result)
                {
                    int error = CommDlgExtendedError();
                    if (error != 0) throw new IOException("The file dialog could not open (" + error + ").");
                    return null;
                }
                return request.SelectedPath();
            }
        }
    }
}
