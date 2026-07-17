using DeepSeekSpendWidget.Models;

namespace DeepSeekSpendWidget.Storage;

internal sealed record StoredState(WidgetSnapshot? Snapshot, AppSettings Settings);
