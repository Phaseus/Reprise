using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Reprise.Desktop;

public partial class MainWindow
{
    private readonly Tutorial tutorial;
    private Control? highlighted;

    private async Task OfferTutorialAsync()
    {
        var start = new Button { Content = "Start tutorial", Classes = { "primary" }, IsDefault = true };
        var skip = new Button { Content = "Skip", IsCancel = true };
        var welcome = new Window
        {
            Title = "Welcome to Reprise", Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new(26), Spacing = 16,
                Children =
                {
                    new TextBlock { Text = "Take a guided tour?", FontWeight = FontWeight.Bold, FontSize = 23 },
                    new TextBlock
                    {
                        Text = "Set up your game, name sounds, try a replacement and tune its loop. " +
                            "Work in the real editor at your own pace. You can skip any step or practice with a local audio file.",
                        TextWrapping = TextWrapping.Wrap, LineHeight = 21
                    },
                    new TextBlock { Text = "Reopen it anytime from Help → Interactive tutorial.", Classes = { "hint" } },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10, Children = { skip, start } }
                }
            }
        };
        start.Click += (_, _) => welcome.Close(true);
        skip.Click += (_, _) => welcome.Close(false);
        bool accepted = await welcome.ShowDialog<bool>(this);
        try
        {
            // A second instance may have saved a game while the prompt was open.
            new Preferences(null, []).Save(overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Model.Status = $"Could not remember the tutorial choice. Use a writable folder. {ex.Message}";
        }
        if (accepted) tutorial.Start();
    }

    private void StartTutorial(object? sender, RoutedEventArgs e) => tutorial.Start();
    private void StartReconcilerTutorial(object? sender, RoutedEventArgs e) => tutorial.Start(TutorialTopic.Reconcile);

    private void ShowLesson()
    {
        highlighted?.Classes.Remove("tutorialTarget");
        highlighted = null;
        if (!tutorial.Active || Model.IsWorking) return;
        Sections.SelectedIndex = tutorial.Current.UsesConfigEditor ? 1 : 0;
        if (tutorial.Current.UsesConfigEditor && ConfigPage.Content is ProfileEditor editor)
            editor.ShowTutorialTab(tutorial.Current.Topic);

        // Wait for the selected tab and its virtualized rows to finish layout.
        var topic = tutorial.Target;
        Dispatcher.UIThread.Post(() =>
        {
            if (!tutorial.Active || tutorial.Target != topic || Model.IsWorking) return;
            highlighted = topic switch
            {
                TutorialTopic.Setup => AddGameButton,
                TutorialTopic.Tools or TutorialTopic.Apply => SettingsButton,
                TutorialTopic.Bank => SoundSearch,
                TutorialTopic.Replace => ImportButton,
                TutorialTopic.Loop => AddLoop,
                TutorialTopic.Listen => Model.CanAudition ? AuditionLoop : PlayFromA,
                TutorialTopic.Fades => FadeIn,
                TutorialTopic.Export => ExportButton,
                TutorialTopic.Reconcile => ReconcileButton,
                _ => (ConfigPage.Content as ProfileEditor)?.TutorialTarget(topic)
            };
            highlighted?.Classes.Add("tutorialTarget");
            highlighted?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void TutorialAction(object? sender, RoutedEventArgs e)
    {
        if (!tutorial.CanAct) return;
        ShowLesson();
        switch (tutorial.Target)
        {
            case TutorialTopic.Setup:
                AddGame(sender, e);
                return;
            case TutorialTopic.Tools:
            case TutorialTopic.Apply:
                Settings(sender, e);
                return;
            case TutorialTopic.Replace:
                Import(sender, e);
                return;
            case TutorialTopic.Reconcile:
                Reconcile(sender, e);
                return;
            case TutorialTopic.Export:
                Export(sender, e);
                return;
        }

        Dispatcher.UIThread.Post(() => highlighted?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
    }
}
