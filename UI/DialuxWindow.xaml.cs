using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using LightCalcs.IO;
using LightCalcs.UI.Language;
using LightCalcs.UI.ViewModels;

namespace LightCalcs.UI
{
    /// <summary>The shown area to DIALux and the changes made there back into Revit; see <see cref="DialuxViewModel"/>.</summary>
    public partial class DialuxWindow : Window
    {
        private readonly DialuxViewModel _vm;

        public DialuxWindow(MainViewModel main)
        {
            InitializeComponent();
            DialogFrame.Apply(this);
            new ThemeManager(this).ApplyTheme();
            DataContext = _vm = new DialuxViewModel(main);
            Activated += (s, e) => _vm.ShowArea();                    // another area may have been chosen meanwhile
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = UiText.T("Save for DIALux"), Filter = UiText.T("DIALux exchange file (*.stf)") + "|*.stf", DefaultExt = ".stf", AddExtension = true,
                FileName = _vm.SuggestedName
            };
            if (dialog.ShowDialog(this) == true) await _vm.Send(dialog.FileName);
        }

        private async void Open_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = UiText.T("Open the DIALux project"), Filter = UiText.T("DIALux evo project (*.evo)") + "|*.evo", CheckFileExists = true
            };
            if (dialog.ShowDialog(this) == true) await _vm.Read(dialog.FileName);
        }

        private async void Apply_Click(object sender, RoutedEventArgs e) => await _vm.Apply();

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(_vm.SentFile)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_vm.SentFile}\"") { UseShellExecute = true }); }
            catch (Exception ex) { FileLogger.Log($"DIALux window: {ex}"); }
        }
    }
}
