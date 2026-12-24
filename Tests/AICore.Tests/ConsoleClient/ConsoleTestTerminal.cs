namespace AICore.Tests.ConsoleClient;

internal sealed class ConsoleTestTerminal : IAnsiConsole, IAnsiConsoleInput, IDisposable
{
    private readonly StringWriter output = new();
    private readonly TextWriter writer;
    private readonly Channel<ConsoleKeyInfo> keys = Channel.CreateUnbounded<ConsoleKeyInfo>();
    private readonly IAnsiConsole terminal;

    public ConsoleTestTerminal(int width = 112, int height = 32)
    {
        writer = TextWriter.Synchronized(output);
        terminal = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Interactive = InteractionSupport.Yes,
            Out = new AnsiConsoleOutput(writer)
        });
        Profile.Width = width;
        Profile.Height = height;
    }

    public Profile Profile => terminal.Profile;
    public IAnsiConsoleCursor Cursor => terminal.Cursor;
    public IAnsiConsoleInput Input => this;
    public IExclusivityMode ExclusivityMode => terminal.ExclusivityMode;
    public RenderPipeline Pipeline => terminal.Pipeline;
    public string Output
    {
        get
        {
            lock (writer)
            {
                return output.ToString();
            }
        }
    }

    public void Press(ConsoleKey key) => Enqueue(new ConsoleKeyInfo('\0', key, false, false, false));

    public void Type(string text)
    {
        foreach (var character in text)
        {
            Enqueue(new ConsoleKeyInfo(character, ConsoleKey.NoName, false, false, false));
        }
    }

    public bool IsKeyAvailable() => keys.Reader.TryPeek(out _);
    public ConsoleKeyInfo? ReadKey(bool intercept) => keys.Reader.TryRead(out var key) ? key : null;
    public async Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken) =>
        await keys.Reader.ReadAsync(cancellationToken);

    public void Clear(bool home) => terminal.Clear(home);
    public void Write(IRenderable renderable) => terminal.Write(renderable);
    public void WriteAnsi(Action<AnsiWriter> action) => terminal.WriteAnsi(action);
    public void Dispose() => writer.Dispose();

    private void Enqueue(ConsoleKeyInfo key)
    {
        if (!keys.Writer.TryWrite(key))
        {
            throw new InvalidOperationException("The test input was already closed.");
        }
    }
}
