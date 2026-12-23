using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpsDock.App.Services;
using OpsDock.ScreenView.Capture;
using WButton = System.Windows.Controls.Button;
using WComboBox = System.Windows.Controls.ComboBox;
using WBrushes = System.Windows.Media.Brushes;
using WColorConverter = System.Windows.Media.ColorConverter;

namespace OpsDock.App;

public partial class ShellWindow
{
    private void ConsumerSettings_Click(object sender, RoutedEventArgs e) => OpenConsumerSettings();

    private Window? consumerSettingsWindow;
    internal void OpenConsumerSettings()=>OpenConsumerSettingsCore(null);
    internal void OpenConsumerSettingsFromOverlay(Window owner)=>OpenConsumerSettingsCore(owner);
    private void OpenConsumerSettingsCore(Window? settingsOwner)
    {
        if (System.Windows.Application.Current is not App app) return;
        if(consumerSettingsWindow is {IsVisible:true} existing){existing.Activate();return;}
        if(settingsOwner is null&&OwnedWindows.Cast<Window>().Any(w=>w.IsVisible&&w is not SemanticControlWindow))return;
        var state = ConsumerAppearance.Read();
        string Text(string ru, string en) => ConsumerAppearance.Tr(ru, en);
        var body = new StackPanel();
        body.Children.Add(ConsumerDialogs.Header(Text("Настройки", "Settings"),
            Text("Язык, тема, цвет и анимация OpsDock.", "Language, theme, color and motion in OpsDock."), "\uE713"));
        var options = new StackPanel();
        body.Children.Add(options);
        var locales = ConsumerLocale.Languages;
        var language = AddChoice(options, Text("Язык", "Language"), locales.Select(locale => locale.Name).ToArray(),
            Math.Max(0, Array.FindIndex(locales, locale => locale.Code == state.Language)));
        string[] themes = ["system", "dark", "light"];
        var theme = AddChoice(options, Text("Тема", "Theme"),
            [Text("Как в Windows", "System"), Text("Тёмная", "Dark"), Text("Светлая", "Light")],
            Math.Max(0, Array.IndexOf(themes, state.Theme)));
        var colors = ConsumerAppearance.AccentChoices;
        var names = new[]
        {
            Text("Цвет Windows","Windows accent"), Text("Ледяной синий","Ice blue"),
            Text("Бирюза","Teal"), Text("Индиго","Indigo"), Text("Аметист","Amethyst"),
            Text("Розовый","Rose"), Text("Янтарь","Amber"), Text("Графит","Graphite")
        };
        int colorIndex = Array.FindIndex(colors, c => string.Equals(c,state.Accent,StringComparison.OrdinalIgnoreCase));
        var accent = AddChoice(options, Text("Цветовой акцент", "Accent color"), names, colorIndex < 0 ? 1 : colorIndex);
        var chip = new Border { CornerRadius = new CornerRadius(7), Height = 16, Width = 23,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0,0,8,0) };
        void Paint()
        {
            if (accent.SelectedIndex < 0) return;
            var selected = colors[accent.SelectedIndex];
            chip.Background = new SolidColorBrush((System.Windows.Media.Color)WColorConverter.ConvertFromString(
                selected == "system" ? app.ConsumerSystemAccent() : selected));
        }
        accent.SelectionChanged += (_, _) => Paint();
        Paint();
        if (accent.Parent is Grid accentRow)
        {
            if (accentRow.Children[0] is TextBlock accentLabel) accentLabel.Margin = new Thickness(0,0,38,0);
            accentRow.Children.Add(chip);
        }
        var live = new System.Windows.Controls.CheckBox
        {
                        Content = Text("Живой фон", "Animated background"), IsChecked = state.LiveBackground,
            Margin = new Thickness(0,12,0,6)
        };
        live.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"PrimaryTextBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(live, "ConsumerLiveBackground");
        options.Children.Add(live);
        var voiceRates=new[]{-2,0,2};
        var voiceRate=AddChoice(options,Text("Скорость озвучки","Speech rate"),
            [Text("Медленно","Slow"),Text("Обычно","Normal"),Text("Быстро","Fast")],
            state.VoiceRate<0?0:state.VoiceRate>0?2:1);
        var audio=LocalAudioPreferences.Read();
        var defaultDevice=Text("По умолчанию Windows","Windows default");
        var missingDevice=Text("Выбранное устройство недоступно","Selected device unavailable");
        var inputs=LocalVoiceDevices.Choices(LocalVoiceDevices.Inputs(),audio.InputId,defaultDevice,missingDevice);
        var outputs=LocalVoiceDevices.Choices(LocalVoiceDevices.Outputs(),audio.OutputId,defaultDevice,missingDevice);
        var microphone=AddChoice(options,Text("Микрофон","Microphone"),inputs.Select(x=>x.Name).ToArray(),LocalVoiceDevices.SelectedIndex(inputs,audio.InputId));
        var playback=AddChoice(options,Text("Озвучка · устройство вывода","Speech output device"),outputs.Select(x=>x.Name).ToArray(),LocalVoiceDevices.SelectedIndex(outputs,audio.OutputId));
        microphone.ToolTip=Text("Используется для записи и визуализации только после кнопки «Говорить».","Used for recording and visualization only after pressing Speak.");
        playback.ToolTip=Text("Устройство вывода локальной озвучки OpsDock. Настройки Windows не меняются.","Local OpsDock speech output. Windows settings are unchanged.");
        microphone.ToolTip=playback.ToolTip=Text("Выбор применяется при следующем запуске локального сеанса.","Selection applies to the next local session.");
        // Model is bundled and selected automatically; no consumer path setup.
        string? voiceModel=null;
        var seasonal = new System.Windows.Controls.CheckBox
        {
            Content = Text("Праздничное оформление (авто)", "Seasonal appearance (auto)"),
            IsChecked = state.SeasonalThemes, Margin = new Thickness(0,6,0,6)
        };
        seasonal.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "PrimaryTextBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(seasonal, "ConsumerSeasonalThemes");
        options.Children.Add(seasonal);
        var holidayHint = new TextBlock { Text=Text("В праздники используется собственная цветовая тема. Обычный акцент сохранится и вернётся после отключения или окончания праздника.",
            "Holidays use their own colors. Your usual accent is saved and returns after the holiday or when disabled."),
            TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,0,0,7) };
        holidayHint.SetResourceReference(TextBlock.ForegroundProperty,"SecondaryTextBrush");
        options.Children.Add(holidayHint);
        var startupRegistration=new StartupRegistration(new CurrentUserStartupStore(),Environment.ProcessPath);
        var startupState=startupRegistration.Read();
        bool startupChanged=false;
        var startup=new System.Windows.Controls.CheckBox
        {
            Content=Text("Запускать OpsDock при входе в Windows","Start OpsDock when signing in to Windows"),
            IsChecked=startupState is StartupState.Enabled or StartupState.PreviousBuild,
            IsEnabled=startupState is StartupState.Disabled or StartupState.Enabled or StartupState.PreviousBuild,
            Margin=new Thickness(0,8,0,6)
        };
        startup.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"PrimaryTextBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(startup,"ConsumerWindowsStartup");
        startup.ToolTip=Text("Только запуск приложения. Управление и демонстрация не включаются.","Starts the application only. Control and sharing stay off.");
        startup.Checked+=(_,_)=>startupChanged=true;startup.Unchecked+=(_,_)=>startupChanged=true;
        options.Children.Add(startup);
        var startupHint=new TextBlock{Text=startupState switch{
            StartupState.PreviousBuild=>Text("Запись указывает на предыдущую сборку. Выключи и снова включи, чтобы обновить.","Previous build registered. Toggle off and on to update."),
            StartupState.Conflict or StartupState.Unavailable=>Text("Автозапуск недоступен. Существующая запись не изменяется.","Startup setting unavailable. The existing entry is unchanged."),
            _=>Text("Приложение запустится при входе. Сеанс управления всегда включается отдельно.","The app starts at sign-in. Control sessions always require separate preparation.")},
            TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,0,0,7)};
        startupHint.SetResourceReference(TextBlock.ForegroundProperty,"SecondaryTextBrush");options.Children.Add(startupHint);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = WBrushes.IndianRed };
        body.Children.Add(error);
        var done = new WButton { Content = Text("Готово", "Done"), Padding = new Thickness(12,9,12,9), FontSize = 13,
            Margin = new Thickness(0,6,0,0), IsDefault = true, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, MinWidth = 97 };
        System.Windows.Automation.AutomationProperties.SetAutomationId(done, "ConsumerSettingsDone");
        body.Children.Add(done);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Min(560, SystemParameters.WorkArea.Height * .72) };
        var window = ConsumerDialogs.Create(settingsOwner??this, Text("Настройки OpsDock", "OpsDock settings"), scroll, 438);
        consumerSettingsWindow=window;
        window.Closed+=(_,_)=>{if(ReferenceEquals(consumerSettingsWindow,window))consumerSettingsWindow=null;};
        done.Click += (_, _) =>
        {
            if (theme.SelectedIndex < 0 || accent.SelectedIndex < 0 || language.SelectedIndex < 0) return;
            var selected = new ConsumerAppearance(locales[language.SelectedIndex].Code,
                themes[theme.SelectedIndex], colors[accent.SelectedIndex], live.IsChecked == true,
                state.OptimizedCapture, seasonal.IsChecked == true,voiceRates[Math.Max(0,voiceRate.SelectedIndex)],voiceModel);
            if (!app.SaveConsumerAppearance(selected))
            {
                error.Text = Text("Не удалось сохранить настройки.", "Settings could not be saved.");
                return;
            }
            if(microphone.SelectedIndex<0||playback.SelectedIndex<0||!(new LocalAudioPreferences(inputs[microphone.SelectedIndex].Id,outputs[playback.SelectedIndex].Id)).Save())
            {
                error.Text=Text("Не удалось сохранить аудиоустройства.","Could not save audio devices.");return;
            }
            if(startupChanged&&!startupRegistration.TrySet(startup.IsChecked==true))
            {
                error.Text=Text("Оформление сохранено, но автозапуск изменить не удалось.","Appearance saved, but startup registration could not be changed.");
                return;
            }
            window.Close();
            RefreshConsumerAtmosphere(selected.LiveBackground);
            RefreshConsumerShows();
        };

        if(settingsOwner is not null){window.WindowStartupLocation=WindowStartupLocation.CenterScreen;window.Topmost=true;window.Show();window.Activate();return;}
        try { BeginConsumerModal(); window.ShowDialog(); }
        finally { EndConsumerModal(); }
    }

    private static WComboBox AddChoice(StackPanel panel, string title, string[] choices, int index)
    {
        var row = new Grid { Margin = new Thickness(0,4,0,4) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });
        var label = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,10,0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        label.SetResourceReference(TextBlock.FontFamilyProperty, "ConsumerSmallFont");
        row.Children.Add(label);
        var combo = new WComboBox { ItemsSource = choices, SelectedIndex = index, MinHeight = 34 };
        System.Windows.Automation.AutomationProperties.SetName(combo, title);
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        panel.Children.Add(row);
        return combo;
    }
}
