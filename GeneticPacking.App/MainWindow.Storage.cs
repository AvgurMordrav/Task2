using Avalonia.Controls;
using Avalonia.Interactivity;
using GeneticPacking.Core;
using GeneticPacking.Storage;

namespace GeneticPacking.App;

public partial class MainWindow
{
    private readonly TaskStore _store = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GeneticPacking", "tasks.db"));
    private Checkpoint? _point;
    private bool _storageBusy;

    private void SetPoint(Checkpoint? point)
    {
        _point = point;
        SaveButton.IsEnabled = !_storageBusy && point != null;
        ResumeButton.IsEnabled = !_storageBusy && _cts == null && point != null;
        SaveButton.Content = point == null ? "Сохранить" : $"Сохранить №{point.Generation}";
    }

    private async Task WithStorage(Func<Task> action)
    {
        if (_storageBusy) return;
        _storageBusy = true;
        SetBusy(_cts != null);
        try { await action(); }
        catch (Exception ex) { StorageText.Text = ex.GetBaseException().Message; }
        finally
        {
            _storageBusy = false;
            SetBusy(_cts != null);
        }
    }

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_point is not { } state) return;
        string name = SaveName.Text?.Trim() ?? "";
        await WithStorage(async () =>
        {
            StorageText.Text = "Сохранение…";
            await Task.Run(() => _store.Save(name, state));
            SavedNames.ItemsSource = await Task.Run(_store.Names);
            SavedNames.SelectedItem = name;
            StorageText.Text = $"Сохранено «{name}», поколение {state.Generation}.";
        });
    }

    private async void Load_Click(object? sender, RoutedEventArgs e)
    {
        if (SavedNames.SelectedItem is not string name)
        {
            StorageText.Text = "Выберите задачу из списка.";
            return;
        }
        await WithStorage(async () =>
        {
            var state = await Task.Run(() => _store.Load(name));
            var input = state.Input;
            ScenarioBox.SelectedIndex = 0;
            ModeBox.SelectedIndex = state.Mode;
            for (int i = 0; i < CountNames.Length; i++)
                this.FindControl<NumericUpDown>(CountNames[i])!.Value = input.Counts[i];
            PopulationBox.Value = input.Population;
            GenerationsBox.Value = input.Generations;
            MutationBox.Value = (decimal)input.Mutation;
            SeedBox.Value = input.Seed;
            if (state.Mode == 3) ServicesBox.Text = string.Join("\n", state.Islands.Select(i => i.Address));
            _best = state.Best;
            _history.Clear();
            _visibleFrames = 0;
            TimingText.Text = "";
            SaveName.Text = "";
            StorageText.Text = $"«{name}» · поколение {state.Generation} из {input.Generations}. " +
                "Можно увеличить число поколений и нажать «Продолжить».";
            SetPoint(state);
            Draw();
            DrawHistory();
        });
    }

    private void Resume_Click(object? sender, RoutedEventArgs e)
    {
        if (_point is { } point) RunSearch(point);
    }
}
