using System.Runtime.InteropServices;

namespace MonitorSwitch.Setup;

/// <summary>Makes a shortcut. Windows' own objects are called through their tables of functions: Native AOT has no COM interop for them.</summary>
internal static unsafe class ShellLink
{
    [DllImport("ole32")] private static extern int CoInitializeEx(nint reserved, uint apartment);
    [DllImport("ole32")] private static extern int CoCreateInstance(Guid* type, nint outer, uint context, Guid* what, nint* made);

    public static void Create(string file, string program, string folder)
    {
        CoInitializeEx(0, 2);
        Guid type = new("00021401-0000-0000-C000-000000000046"), link = new("000214F9-0000-0000-C000-000000000046"), saver = new("0000010B-0000-0000-C000-000000000046");
        nint item, store;
        Marshal.ThrowExceptionForHR(CoCreateInstance(&type, 0, 1, &link, &item));
        try
        {
            void** calls = *(void***)item;
            fixed (char* text = program) Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int>)calls[20])(item, text)); // SetPath
            fixed (char* text = folder) Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int>)calls[9])(item, text)); // SetWorkingDirectory
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, Guid*, nint*, int>)calls[0])(item, &saver, &store)); // QueryInterface: IPersistFile
            try { fixed (char* text = file) Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int, int>)(*(void***)store)[6])(store, text, 1)); } // Save
            finally { ((delegate* unmanaged<nint, uint>)(*(void***)store)[2])(store); }
        }
        finally { ((delegate* unmanaged<nint, uint>)(*(void***)item)[2])(item); }
    }
}
