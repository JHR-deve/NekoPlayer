using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public sealed record MusicSourceChoice(int Id, string Name, MusicSourceKind? Kind = null)
{
    public bool IsNetease => Kind == MusicSourceKind.Netease;
    public bool IsKugou => Kind == MusicSourceKind.Kugou;
    public bool IsCloud => !IsNetease && !IsKugou && (Kind is not null || Id == -2);
}

/// <summary>音乐库与歌单库共用的来源筛选，使用已登记来源。</summary>
public sealed class MusicSourceFilterViewModel : ObservableObject
{
    private readonly MusicDatabaseService _database;
    private readonly AppViewModel _app;
    private readonly LibraryQueries _queries;
    private readonly ILogger<MusicSourceFilterViewModel> _logger;

    public ObservableCollection<MusicSourceChoice> Choices { get; } = [];
    public MusicSourceChoice? SelectedSource
    {
        get;
        set
        {
            if (!SetProperty(ref field, value) || value is null) return;
            _app.State.Browse.SourceFilterId = value.Id;
            _queries.SetSourceFilter(value.Id);
            _app.RefreshDataSource();
        }
    }

    public MusicSourceFilterViewModel(MusicDatabaseService database, AppViewModel app, LibraryQueries queries,
        ILogger<MusicSourceFilterViewModel> logger)
    {
        _database = database;
        _app = app;
        _queries = queries;
        _logger = logger;
        Choices.Add(new(-1, ToolUtils.GetString("MusicSourceAll")));
        Choices.Add(new(0, ToolUtils.GetString("MusicSourceLocal")));
        Choices.Add(new(-2, ToolUtils.GetString("OnlineMusicSources")));
        SelectedSource = Choices[0];
    }

    public async Task LoadAsync()
    {
        try
        {
            var sources = await _database.Sources.ListAsync();
            if (!_app.CanPublishState) return;
            int selected = SelectedSource?.Id ?? -1;
            while (Choices.Count > 3) Choices.RemoveAt(Choices.Count - 1);
            var next = Choices[0];
            foreach (var choice in Choices)
                if (choice.Id == selected) next = choice;
            foreach (var source in sources)
            {
                // 修复孤儿时补登记的失效记录没有对应账号或服务器。
                if (source.RefId == 0) continue;
                var choice = new MusicSourceChoice(source.Id, source.Name, source.SourceKind);
                Choices.Add(choice);
                if (choice.Id == selected) next = choice;
            }
            SelectedSource = next;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取音乐来源筛选项失败");
        }
    }
}
