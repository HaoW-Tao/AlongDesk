using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal static class TextClipboard
{
    public const int MaxCharacters = 4000;
    private const uint UnicodeText = 13;

    public static async Task<object> ExecuteAsync(JsonElement p, bool write, CancellationToken cancellation)
    {
        string? text = write ? p.GetProperty("text").GetString() ?? throw new ArgumentException("text is required.") : null;
        if (text?.Length > MaxCharacters || text?.Contains('\0') == true)
            throw new ArgumentException("Clipboard text: at most 4000 characters, no NUL.");
        // A real HWND is required when EmptyClipboard assigns ownership. This short-lived window is never shown.
        TaskCompletionSource<object> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            NativeWindow owner = new();
            bool opened = false;
            IntPtr allocation = IntPtr.Zero;
            try
            {
                owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = "AlongDesk clipboard" });
                for (int i = 0; i < 20; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (OpenClipboard(owner.Handle)) { opened = true; break; }
                    Thread.Sleep(25);
                }
                if (!opened) throw new ApiException("clipboard_busy", "Clipboard is in use; nothing was changed.");
                uint sequence = GetClipboardSequenceNumber();
                if (p.TryGetProperty("expectedSequence", out JsonElement expected) && expected.GetUInt32() != sequence)
                    throw new ApiException("clipboard_changed", "Clipboard sequence changed; nothing was changed.");
                if (write)
                {
                    byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                    allocation = GlobalAlloc(0x42, (UIntPtr)bytes.Length);
                    if (allocation == IntPtr.Zero) throw new OutOfMemoryException();
                    IntPtr address = GlobalLock(allocation);
                    if (address == IntPtr.Zero) throw new ApiException("clipboard_unavailable", "Cannot allocate clipboard data.");
                    try { Marshal.Copy(bytes, 0, address, bytes.Length); }
                    finally { GlobalUnlock(allocation); }
                    cancellation.ThrowIfCancellationRequested();
                    if (!EmptyClipboard()) throw new ApiException("clipboard_unavailable", "Cannot open clipboard for writing.");
                    if (SetClipboardData(UnicodeText, allocation) == IntPtr.Zero)
                        throw new ApiException("clipboard_write_failed", "Clipboard was emptied, but text insertion failed; observe again.");
                    allocation = IntPtr.Zero; // OS owns the data after SetClipboardData succeeds.
                    completion.SetResult(new { sequence = GetClipboardSequenceNumber(), format = "unicode_text", written = true });
                }
                else
                {
                    if (!IsClipboardFormatAvailable(UnicodeText))
                        completion.SetResult(new { sequence, format = "unicode_text", available = false, text = (string?)null });
                    else
                    {
                        IntPtr data = GetClipboardData(UnicodeText);
                        IntPtr address = GlobalLock(data);
                        if (address == IntPtr.Zero) throw new ApiException("clipboard_unavailable", "Cannot read clipboard text.");
                        try
                        {
                            ulong characters = GlobalSize(data).ToUInt64() / 2;
                            int length = 0;
                            while ((ulong)length < characters && length <= MaxCharacters && Marshal.ReadInt16(address, length * 2) != 0) length++;
                            bool truncated = length > MaxCharacters;
                            string value = Marshal.PtrToStringUni(address, Math.Min(length, MaxCharacters)) ?? "";
                            completion.SetResult(new { sequence, format = "unicode_text", available = true, text = value, truncated });
                        }
                        finally { GlobalUnlock(data); }
                    }
                }
            }
            catch (Exception error) { completion.TrySetException(error); }
            finally
            {
                if (allocation != IntPtr.Zero) GlobalFree(allocation);
                if (opened) CloseClipboard();
                owner.DestroyHandle();
            }
        }) { IsBackground = true, Name = "AlongDesk clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // Do not abandon a writer after it starts: pause must wait until this operation has really stopped.
        try { return await completion.Task; }
        finally { thread.Join(); }
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr memory);
}
