using System.ComponentModel;
using System.Text.Json.Serialization;

namespace FrostNote.App.Core;

/// <summary>
/// 一条备忘。属性名会直接落进 notes.json，而 DSH 是通过那个文件跟本程序交互的，
/// 所以这些名字（id/text/isDone/createdAt/updatedAt）属于对外契约，改名前想清楚。
/// </summary>
public sealed class NoteItem : INotifyPropertyChanged
{
    private string _text = string.Empty;
    private bool _isDone;
    private bool _isEditing;
    private string _dragHint = "none";

    public string Id { get; set; } = Guid.NewGuid().ToString("n")[..8];

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            UpdatedAt = DateTimeOffset.Now;
            Raise(nameof(Text));
        }
    }

    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (_isDone == value) return;
            _isDone = value;
            UpdatedAt = DateTimeOffset.Now;
            Raise(nameof(IsDone));
        }
    }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>纯界面状态（是否处于行内编辑），不落盘。</summary>
    [JsonIgnore]
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value) return;
            _isEditing = value;
            Raise(nameof(IsEditing));
        }
    }

    /// <summary>拖拽时的插入位置提示：none / above / below，纯界面状态，不落盘。</summary>
    [JsonIgnore]
    public string DragHint
    {
        get => _dragHint;
        set
        {
            if (_dragHint == value) return;
            _dragHint = value;
            Raise(nameof(DragHint));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
