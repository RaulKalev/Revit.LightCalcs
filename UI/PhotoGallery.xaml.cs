using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using LightCalcs.UI.Language;
using LightCalcs.UI.ViewModels;

namespace LightCalcs.UI
{
    /// <summary>The project's latest photorealistic pictures (<see cref="PhotoGalleryViewModel"/>) with the folder they are saved to.</summary>
    public partial class PhotoGallery : UserControl
    {
        public PhotoGallery() { InitializeComponent(); }

        /// <summary>Called before a dialog opens over the list.</summary>
        public Action OnDialog { get; set; }

        PhotoGalleryViewModel Pictures => DataContext as PhotoGalleryViewModel;

        void Open_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is PhotoRow row) Start(row.Photo.Path);
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Pictures != null) Start(Pictures.Main.PhotoFolder);
        }

        void ChangeFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Pictures == null) return;
            MainViewModel main = Pictures.Main;
            Window owner = Window.GetWindow(this);
            OnDialog?.Invoke();
            AskFolder(owner, main);
        }

        /// <summary>The picture's own program or the file browser shows it.</summary>
        static void Start(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Win32Exception ex) { IO.FileLogger.Log($"{path} could not be opened: {ex.Message}"); }
        }

        /// <summary>Asks where the project's pictures go and remembers it; false when the user gave no folder.</summary>
        internal static bool AskFolder(Window owner, MainViewModel main)
        {
            string text = main.PhotoFolder.Length > 0 && !main.HasPhotoFolder ? "The folder of this project's pictures is not there any more. Choose where they are saved from now on."
                : "Folder for this project's photorealistic pictures. Every new picture is saved there by itself.";
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = UiText.T(text), ShowNewFolderButton = true, SelectedPath = main.SuggestedPhotoFolder })
            {
                if (dialog.ShowDialog(new DialogOwner(owner)) != System.Windows.Forms.DialogResult.OK || string.IsNullOrEmpty(dialog.SelectedPath)) return false;
                main.SetPhotoFolder(dialog.SelectedPath);
                return true;
            }
        }

        /// <summary>The folder for a picture about to be made, asked when the project has none; null when the user gave none.</summary>
        internal static string FolderFor(Window owner, MainViewModel main) => main.HasPhotoFolder || AskFolder(owner, main) ? main.PhotoFolder : null;

        sealed class DialogOwner : System.Windows.Forms.IWin32Window
        {
            public DialogOwner(Window window) { Handle = window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle; }
            public IntPtr Handle { get; }
        }
    }
}
