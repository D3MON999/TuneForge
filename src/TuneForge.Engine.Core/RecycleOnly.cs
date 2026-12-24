using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TuneForge.Engine.Core;

/// <summary>
/// Moves a file or folder to the Recycle Bin. The usual calls quietly delete for good when a drive has no bin or the
/// file is too big for it. Here a drive without a bin is refused, and for a file that's too big Windows asks first.
/// </summary>
public static class RecycleOnly
{
    private const uint NoWindows = 0x0614;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint StopAtFirstError = 0x00100000;

    /// <summary>Overrides NoWindows for this one question. Windows says "recyclable" about files too big for the bin, so the check below misses them.</summary>
    private const uint AskBeforePermanent = 0x4000;

    public static bool Move(string path)
    {
        // The shell needs a single-threaded apartment, and callers run on pool threads.
        var moved = false;
        var thread = new Thread(() => moved = MoveOnThisThread(path));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return moved;
    }

    private static bool MoveOnThisThread(string path)
    {
        try
        {
            var kind = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(path, 0, ref kind, out var item);
            var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"), throwOnError: true)!)!;
            operation.SetOperationFlags(NoWindows | RecycleOnDelete | StopAtFirstError | AskBeforePermanent);
            using var app = Process.GetCurrentProcess();
            operation.SetOwnerWindow(app.MainWindowHandle);
            operation.DeleteItem(item, new RefusePermanent());
            operation.PerformOperations();
            return !operation.GetAnyOperationsAborted() && !Path.Exists(path);
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
        {
            return false;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid kind, out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem;

    /// <summary>Only the calls used here have real parameters. The rest hold their place, because COM goes by order.</summary>
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();

        void Unadvise();

        void SetOperationFlags(uint flags);

        void SetProgressMessage();

        void SetProgressDialog();

        void SetProperties();

        void SetOwnerWindow(nint window);

        void ApplyPropertiesToItem();

        void ApplyPropertiesToItems();

        void RenameItem();

        void RenameItems();

        void MoveItem();

        void MoveItems();

        void CopyItem();

        void CopyItems();

        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);

        void DeleteItems();

        void NewItem();

        void PerformOperations();

        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();

        [PreserveSig] int FinishOperations(int result);

        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);

        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);

        [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint name);

        [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);

        [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint name);

        [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);

        [PreserveSig] int PreDeleteItem(uint flags, nint item);

        [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);

        [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);

        [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);

        [PreserveSig] int UpdateProgress(uint total, uint done);

        [PreserveSig] int ResetTimer();

        [PreserveSig] int PauseTimer();

        [PreserveSig] int ResumeTimer();
    }

    private sealed class RefusePermanent : IFileOperationProgressSink
    {
        private const uint GoesToTheBin = 0x80;
        private const int Abort = unchecked((int)0x80004004);

        public int PreDeleteItem(uint flags, nint item) => (flags & GoesToTheBin) != 0 ? 0 : Abort;

        public int StartOperations() => 0;

        public int FinishOperations(int result) => 0;

        public int PreRenameItem(uint flags, nint item, nint name) => 0;

        public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;

        public int PreMoveItem(uint flags, nint item, nint folder, nint name) => 0;

        public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => 0;

        public int PreCopyItem(uint flags, nint item, nint folder, nint name) => 0;

        public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => 0;

        public int PostDeleteItem(uint flags, nint item, int result, nint created) => 0;

        public int PreNewItem(uint flags, nint folder, nint name) => 0;

        public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => 0;

        public int UpdateProgress(uint total, uint done) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }
}
