namespace AICore.Modules.Models;

public sealed record SessionTurnContext(ChatTurnReceiptDto Turn, ChatRuntimeRevisionDto RuntimeSettings);
