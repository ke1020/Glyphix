using System.Collections.ObjectModel;
using Glyphix.Core.Domain;

namespace Glyphix.Desktop.Services;

/// <summary>识别结果记录：预览页与批量页共享，只在 UI 线程读写。</summary>
public sealed record ResultRecord(
    OcrResult Result,
    string SourcePath,
    string EngineName,
    string Language,
    DateTimeOffset CompletedAt)
{
    public string FileName => Path.GetFileName(SourcePath);
}

public interface IResultStore
{
    ObservableCollection<ResultRecord> Items { get; }

    event EventHandler<ResultRecord>? Added;

    void Add(ResultRecord record);

    void Clear();
}

public sealed class ResultStore : IResultStore
{
    public ObservableCollection<ResultRecord> Items { get; } = [];

    public event EventHandler<ResultRecord>? Added;

    public void Add(ResultRecord record)
    {
        Items.Add(record);
        Added?.Invoke(this, record);
    }

    public void Clear() => Items.Clear();
}
