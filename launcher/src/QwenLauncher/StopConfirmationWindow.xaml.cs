using System.Windows;

namespace QwenLauncher;

/// <summary>
/// Модальное подтверждение команды «Остановить»: защита рабочей модели от
/// случайного останова. Отмена — действие по умолчанию (Enter и Esc отклоняют
/// остановку); подтверждение требует явного нажатия «Остановить модель».
/// </summary>
public partial class StopConfirmationWindow : Window
{
    public StopConfirmationWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => CancelButton.Focus();
    }

    /// <summary>Пояснение, что произойдёт при остановке (задаётся главным окном).</summary>
    public string Details
    {
        get => DetailsText.Text;
        set => DetailsText.Text = value;
    }

    void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}