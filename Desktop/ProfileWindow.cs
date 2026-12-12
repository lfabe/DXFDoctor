using System.Windows;
using System.Windows.Controls;
using System.Globalization;
using Doctor;

namespace Desktop;

public sealed class ProfileWindow : Window
{
    public Profile? Choice;
    static readonly string[] Roles = ["Не назначен", "Резка", "Гравировка", "Построение"];
    public static string Label(Role r) => Roles[(int)r];
    static readonly double?[] Scales = [null, 1, 25.4, 10, 1000];
    public ProfileWindow(Document doc, Profile profile)
    {
        Style = (Style)FindResource(typeof(Window));
        Title = "Профиль · Лазерная резка";
        Width = 555;
        Height = 730;
        MinHeight = 400;
        MinWidth = 510;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = System.Windows.Media.Brushes.White;
        var dock = new DockPanel { Margin = new Thickness(22) };
        var body = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var action = new Button { Content = "Применить и проверить", Style = (Style)FindResource("Primary"), IsDefault = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        buttons.Children.Add(new Button { Style = (Style)FindResource("TopicHelp") });
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true });
        buttons.Children.Add(action);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(scroll);
        Content = dock;
        void TitleRow(string name) => body.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("H"), Margin = new(0, 8, 0, 8) });
        void Row(string label, Control input)
        {
            var panel = new DockPanel { Margin = new(0, 3, 0, 3) };
            input.Width = 194;
            DockPanel.SetDock(input, Dock.Right);
            panel.Children.Add(input);
            panel.Children.Add(new TextBlock { Text = label, ToolTip = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(panel);
        }
        TitleRow("Единицы и слои");
        string auto = doc.UnitMm switch
        {
            1 => "мм",
            25.4 => "дюймы",
            10 => "см",
            1000 => "м",
            _ => "не заданы"
        };
        var units = new ComboBox { ItemsSource = new[] { "Из файла · " + auto, "Миллиметры", "Дюймы", "Сантиметры", "Метры" }, SelectedIndex = Array.IndexOf(Scales, profile.UnitMm) };
        Row("Единицы DXF", units);
        var layers = new Dictionary<string, ComboBox>();
        foreach (var layer in doc.Layers)
        {
            var box = new ComboBox { ItemsSource = Roles, SelectedIndex = (int)profile.Of(layer) };
            layers.Add(layer, box);
            Row(layer, box);
        }
        TitleRow("Пороги в миллиметрах");
        TextBox Field(string title, double v)
        {
            var box = new TextBox { Text = v.ToString(CultureInfo.CurrentCulture) };
            Row(title, box);
            return box;
        }
        var near = Field("Близкий дубликат", profile.Near);
        var gap = Field("Поиск разрывов", profile.Gap);
        var micro = Field("Короткий сегмент", profile.Short);
        var budget = Field("Смещение при замыкании", profile.Budget);
        var returnLimit = Field("Макс. длина возврата", profile.ReturnLimit);
        TitleRow("Условия проверки");
        CheckBox Flag(string text, bool value)
        {
            var check = new CheckBox { Content = text, IsChecked = value, Margin = new(0, 4, 0, 4) };
            body.Children.Add(check);
            return check;
        }
        var closed = Flag("Требовать замкнутые контуры резки", profile.ClosedCut);
        var clean = Flag("Разрешить очистку дубликатов и наложений", profile.Clean);
        var join = Flag("Предлагать замыкание зазоров", profile.Join);
        var draft = Flag("Разрешить экспорт черновика с ошибками", profile.Draft);
        body.Children.Add(new TextBlock { Text = "Пороги — начальные значения для проверки. Сверьте их с требованиями производства. Роли не меняют имена слоёв.", Style = (Style)FindResource("Muted"), Margin = new(0, 12, 0, 0) });
        static double Value(TextBox field) => double.Parse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
        action.Click += (_, _) =>
        {
            try
            {
                var chosen = new Profile(layers.ToDictionary(p => p.Key, p => (Role)p.Value.SelectedIndex), Scales[units.SelectedIndex],
                    Value(near), Value(gap), Value(micro), Value(budget), closed.IsChecked == true, clean.IsChecked == true, join.IsChecked == true, draft.IsChecked == true, Value(returnLimit))
                    { Dfm = profile.Dfm };
                chosen.Validate();
                Choice = chosen;
                DialogResult = true;
            }
            catch (Exception) { MessageBox.Show(this, "Введите числовые значения от 0 до 1000 мм.", "Параметры профиля"); }
        };
    }
}
