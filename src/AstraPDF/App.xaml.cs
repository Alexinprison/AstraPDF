using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AstraPDF.Core;

[assembly: InternalsVisibleTo("AstraPDF.Tests")]

namespace AstraPDF
{
    public partial class App : Application
    {
        private readonly StartupRouter router = new StartupRouter();
        private readonly Queue<(string Path, DocumentView Origin)> requests = new Queue<(string, DocumentView)>();
        private TabHost host;
        private bool initialized, readyToOpen, drainScheduled, exiting;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                OpenDocuments(e.Args);
                if (router.TryForwardOrListen(e.Args, paths => OpenDocuments(paths)))
                {
                    Shutdown();
                    return;
                }

                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Native.FPDF_InitLibrary();
                initialized = true;
                host = new TabHost();
                MainWindow = host;
                host.AddDocument(new DocumentView());
                host.Closed += (sender, args) => Shutdown();
                host.Show();
                lock (requests)
                {
                    readyToOpen = true;
                    ScheduleDrain();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Lang.T("Could not start AstraPDF. Extract the complete package first.", "启动失败。请先完整解压程序包。") + "\n\n" + ex.Message, "AstraPDF", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        internal DocumentView FindDocument(string fullPath, DocumentView except = null) =>
            host.Documents.FirstOrDefault(view => view != except && view.HoldsPath(fullPath));

        // The shell's IPC thread only queues file names. It can acknowledge an open even
        // while the UI thread is rendering a large PDF or asking for a document password.
        internal void OpenDocuments(string[] paths, DocumentView origin = null)
        {
            lock (requests)
            {
                if (exiting || Dispatcher.HasShutdownStarted) throw new OperationCanceledException();
                if (paths.Length == 0) requests.Enqueue((null, origin));
                else foreach (string path in paths) requests.Enqueue((StartupRouter.ResolveArgument(path), origin));
                ScheduleDrain();
            }
        }

        internal bool HasOpenRequests { get { lock (requests) return requests.Count > 0; } }
        internal bool IsOpeningDocument { get; private set; }

        // Commit the last close against the same queue that accepts forwarded launches.
        // Once committed, new launches can immediately take ownership of the pipe.
        internal bool TryCommitHostClose()
        {
            lock (requests)
            {
                if (requests.Count > 0 || IsOpeningDocument) return false;
                exiting = true;
            }
            router.Dispose();
            return true;
        }

        internal void ResumeOpenRequests()
        {
            lock (requests) ScheduleDrain();
        }

        private void ScheduleDrain()
        {
            if (!readyToOpen || exiting || drainScheduled || requests.Count == 0) return;
            drainScheduled = true;
            Dispatcher.BeginInvoke(new Action(DrainRequests));
        }

        private async void DrainRequests()
        {
            try
            {
                while (!host.IsClosingDocuments && HasOpenRequests)
                {
                    await DocumentView.WaitForDialogsAsync();
                    if (host.IsClosingDocuments) break;
                    (string Path, DocumentView Origin) request;
                    lock (requests) request = requests.Dequeue();
                    IsOpeningDocument = true;
                    try { OpenDocument(request.Path, request.Origin); }
                    finally { IsOpeningDocument = false; }
                    if (HasOpenRequests) await Dispatcher.Yield(DispatcherPriority.Background);
                }
            }
            finally
            {
                lock (requests)
                {
                    drainScheduled = false;
                    if (!host.IsClosingDocuments) ScheduleDrain();
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        private void OpenDocument(string path, DocumentView origin)
        {
            var previous = host.ActiveDocument;
            var caller = origin != null && host.Documents.Contains(origin) ? origin : previous;
            if (host.WindowState == WindowState.Minimized)
                ShowWindow(new WindowInteropHelper(host).Handle, 9 /* SW_RESTORE */);
            host.Activate();
            if (path == null) return;
            host.ExitFullScreen();

            string fullPath;
            try { fullPath = Path.GetFullPath(path); }
            catch (Exception ex) { caller.ShowOpenError(path, ex); return; }
            var existing = FindDocument(fullPath);
            if (existing != null) { host.ShowDocument(existing); return; }

            var target = host.Documents.FirstOrDefault(view => view.DocumentPath == null);
            bool added = target == null;
            if (added)
            {
                target = new DocumentView();
                host.AddDocument(target);
            }
            else host.ShowDocument(target);

            if (!target.TryOpenDocument(fullPath) && added)
            {
                host.RemoveDocument(target);
                if (previous != null && host.Documents.Contains(previous)) host.ShowDocument(previous);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            lock (requests) exiting = true;
            router.Dispose();
            if (initialized) Native.FPDF_DestroyLibrary();
            base.OnExit(e);
        }
    }
}
