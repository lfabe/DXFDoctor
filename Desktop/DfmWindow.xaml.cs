using Doctor;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Desktop;

public partial class DfmWindow : Window
{
    readonly DfmLibrary library;
    readonly TextBox[] fields;
    public DfmProfile? Choice { get; private set; }

    public DfmWindow(DfmProfile? current, DfmLibrary? storage = null)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        library = storage ?? new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DXFDoctor", "dfm.json"));
        StockName.ItemsSource = Material.Catalogue.Select(m => m.Name).ToArray();
        string[] labels = ["Мин. диаметр отверстия", "Мин. ширина паза", "Мин. перемычка",
            "Мин. отступ до края", "Мин. угол, °", "Мин. внутренний радиус", "Ширина реза", "Ширина листа", "Высота листа"];
        fields = labels.Select((label, index) =>
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 10, 4) };
            var input = new TextBox { Width = 85, MaxLength = 24, TextAlignment = TextAlignment.Right };
            DockPanel.SetDock(input, Dock.Right);
            row.Children.Add(input);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            (index < 7 ? Limits : Field).Children.Add(row);
            return input;
        }).ToArray();
        ShowProfile(current ?? new("Новый профиль"));
        Loaded += (_, _) => Try(() =>
        {
            Presets.ItemsSource = library.Load();
            Presets.SelectedItem = Presets.Items.Cast<DfmProfile>().FirstOrDefault(p => p == current);
        });
    }

    void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void Choose(object sender, SelectionChangedEventArgs e)
    {
        RemovePreset.IsEnabled = Presets.SelectedItem != null;
        if (Presets.SelectedItem is DfmProfile profile) ShowProfile(profile);
    }
    void Example(object sender, RoutedEventArgs e)
    {
        Presets.SelectedIndex = -1;
        ShowProfile(DfmProfile.Example);
    }
    void ChangeMaterial(object sender, SelectionChangedEventArgs e)
    {
        if (StockName.SelectedIndex >= 0)
            Density.Text = Material.Catalogue[StockName.SelectedIndex].DensityKgM3.ToString();
    }
    internal void ShowProfile(DfmProfile p)
    {
        TitleInput.Text = p.Name;
        Machine.Text = p.Machine;
        UseStock.IsChecked = p.Stock != null;
        StockName.Text = p.Stock?.Material ?? Material.Catalogue[0].Name;
        Thickness.Text = p.Stock?.ThicknessMm.ToString("0.###############") ?? "";
        Density.Text = (p.Stock?.DensityKgM3 ?? Material.Catalogue[0].DensityKgM3).ToString("0.###############");
        Rotate.IsChecked = p.Rotate;
        double[] limits = [p.Hole, p.Slot, p.Web, p.EdgeClearance, p.Angle, p.InsideRadius, p.Kerf, p.MaxWidth, p.MaxHeight];
        for (int i = 0; i < fields.Length; i++)
            fields[i].Text = limits[i] == 0 ? "" : limits[i].ToString("0.###############");
    }
    internal DfmProfile Read()
    {
        static double Number(TextBox input)
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return 0;
            if (double.TryParse(input.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                return n;
            input.Focus();
            throw new ArgumentException("Введите неотрицательное число. Допустимы точка и запятая.");
        }
        Sheet? stock = UseStock.IsChecked == true ? new(StockName.Text.Trim(), Number(Density), Number(Thickness)) : null;
        var v = fields.Select(Number).ToArray();
        var p = new DfmProfile(TitleInput.Text.Trim(), Machine.Text.Trim(), stock, v[0], v[1], v[2], v[3], v[4],
            v[7], v[8], Rotate.IsChecked == true, v[5], v[6]);
        p.Validate();
        return p;
    }
    bool Confirm(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    void Save(object sender, RoutedEventArgs e) => Try(() =>
    {
        var profile = Read();
        if (library.Load().Any(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase)) &&
            !Confirm($"Заменить сохранённый профиль «{profile.Name}»?")) return;
        library.Save(profile);
        Presets.ItemsSource = library.Load();
        Presets.SelectedItem = profile;
    });
    void Delete(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (Presets.SelectedItem is not DfmProfile profile || !Confirm($"Удалить профиль «{profile.Name}» из списка?")) return;
        library.Delete(profile.Name);
        Presets.ItemsSource = library.Load();
    });
    void Disable(object sender, RoutedEventArgs e) => DialogResult = true;
    void Apply(object sender, RoutedEventArgs e) => Try(() => { Choice = Read(); DialogResult = true; });
}
