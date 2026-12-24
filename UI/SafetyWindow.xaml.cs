using System.Windows;
using System.Windows.Controls;
using LightCalcs.UI.ViewModels;

namespace LightCalcs.UI
{
    /// <summary>Which families of the model are safety equipment; see <see cref="SafetyViewModel"/>.</summary>
    public partial class SafetyWindow : Window
    {
        private readonly SafetyViewModel _vm;

        public SafetyWindow(MainViewModel main)
        {
            InitializeComponent();
            DialogFrame.Apply(this);
            new ThemeManager(this).ApplyTheme();
            DataContext = _vm = new SafetyViewModel(main);
            Loaded += async (s, e) => { SearchBox.Focus(); await _vm.Read(); };
        }

        private async void Use_Click(object sender, RoutedEventArgs e)
        {
            TypeList.CommitEdit(DataGridEditingUnit.Row, true);      // a name still being typed counts
            if (await _vm.Use()) Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
