using Avalonia.Controls;
using Avalonia.Interactivity;
using Showflow.Core;
using Showflow.Storage;

namespace Showflow.App;

public partial class MainWindow : Window
{
    private readonly LocalProjectStore _store = new();

    public MainWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await RefreshProjectsAsync();
    }

    private async void CreateProject_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var project = new RecordingProject
            {
                Title = $"Untitled recording {DateTime.Now:yyyy-MM-dd HH:mm}"
            };
            await _store.SaveAsync(project);
            await RefreshProjectsAsync();
        }
        catch (Exception ex)
        {
            ProjectsText.Text = $"Unable to create project: {ex.Message}";
        }
    }

    private async Task RefreshProjectsAsync()
    {
        try
        {
            var projects = await _store.ListAsync();
            ProjectsText.Text = projects.Count == 0
                ? "No recordings yet. Create a local empty project to test persistence."
                : string.Join(Environment.NewLine, projects.Take(8).Select(p =>
                    $"{p.Title}  •  {p.CreatedAt.ToLocalTime():MMM d, yyyy}"));
        }
        catch (Exception ex)
        {
            ProjectsText.Text = $"Unable to load projects: {ex.Message}";
        }
    }
}
