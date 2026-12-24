namespace AICore.Tests.Providers;

[TestClass]
public sealed class ChatGptSessionStoreTests(TestContext context)
{
    private const string LegacySession = """
        {
          "HostId":"urn:uuid:00000000-0000-0000-0000-000000000001",
          "Registration":{"ClientId":"test-client","Subject":"test-subject","Email":null},
          "Credentials":{"AccessToken":"test-access","RefreshToken":"test-refresh","IdToken":"test-id",
            "Scope":"resource.invoke chatgpt.tokens.use.direct","ExpiresAt":"2026-01-01T10:00:00+00:00"}
        }
        """;

    [TestMethod]
    public async Task ReadsPreviousFormatAndWritesPrivateAtomicReplacement()
    {
        using var data = new PrivateSessionTestData();
        var directory = data.Paths.ChatGptDirectory;
        var store = new ChatGptSessionStore(directory);
        var token = context.CancellationToken;
        using var sessionLock = await store.AcquireAsync(token);
        Assert.AreEqual(new ChatGptSession(), await store.ReadAsync(token));
        await store.SaveAsync(new ChatGptSession(), token);
        var path = Path.Combine(directory, "session.dat");
        await WriteFixtureAsync(path, LegacySession, token);
        var session = await store.ReadAsync(token);
        Assert.IsNotNull(session.Credentials);
        Assert.AreEqual("test-refresh", session.Credentials.RefreshToken);
        Assert.IsNull(session.PendingClientId);
        await store.SaveAsync(session, token);
        Assert.AreEqual(session, await store.ReadAsync(token));
        LocalDataAccess.ValidateFile(path);
        LocalDataAccess.ValidateFile(Path.Combine(directory, "session.lock"));
        Assert.IsFalse(Directory.EnumerateFiles(directory, "*.tmp").Any());
        if (OperatingSystem.IsWindows())
        {
            var bytes = await File.ReadAllBytesAsync(path, token);
            Assert.IsFalse(bytes.AsSpan().IndexOf("test-refresh"u8) >= 0);
        }
        else
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{")]
    [DataRow("""{"HostId":"test","HostId":"test"}""")]
    [DataRow("""{"Registration":{"ClientId":"test-client"}}""")]
    [DataRow("""{"Unknown":"test-secret"}""")]
    [DataRow("""{"Credentials":{"AccessToken":"test-secret","RefreshToken":"r","IdToken":"i","Scope":"resource.invoke chatgpt.tokens.use.direct","ExpiresAt":"2026-01-01T10:00:00+00:00"}}""")]
    [DataRow("""{"Registration":{"ClientId":"client","Subject":"subject"},"Credentials":{"AccessToken":"test-secret","RefreshToken":"r","IdToken":"i","Scope":"resource.invoke","ExpiresAt":"2026-01-01T10:00:00+00:00"}}""")]
    public async Task RejectsCorruptDataWithoutLeakingOrOverwritingIt(string json)
    {
        using var data = new PrivateSessionTestData();
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        var token = context.CancellationToken;
        using var sessionLock = await store.AcquireAsync(token);
        await store.SaveAsync(new ChatGptSession(), token);
        var path = Path.Combine(data.Paths.ChatGptDirectory, "session.dat");
        await WriteFixtureAsync(path, json, token);
        var before = await File.ReadAllBytesAsync(path, token);
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.ReadAsync(token));
        Assert.IsNull(failure.InnerException);
        Assert.IsFalse(failure.Message.Contains("test-secret", StringComparison.Ordinal));
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(path, token));
    }

    [TestMethod]
    public async Task LockContentionHonorsCancellationAndAllowsSubsequentAccess()
    {
        using var data = new PrivateSessionTestData();
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        using (await store.AcquireAsync(context.CancellationToken))
        {
            var waiting = store.AcquireAsync(caller.Token);
            Assert.IsFalse(waiting.IsCompleted);
            await caller.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        }

        using var sessionLock = await store.AcquireAsync(context.CancellationToken);
        Assert.AreEqual(new ChatGptSession(), await store.ReadAsync(context.CancellationToken));
    }

    [TestMethod]
    public async Task RejectsNonPrivateFilesAndInvalidDirectoryAncestors()
    {
        using var data = new PrivateSessionTestData();
        var directory = data.Paths.ChatGptDirectory;
        var store = new ChatGptSessionStore(directory);
        var token = context.CancellationToken;
        using (await store.AcquireAsync(token))
        {
            await store.SaveAsync(new ChatGptSession(), token);
            var file = new FileInfo(Path.Combine(directory, "session.dat"));
            if (OperatingSystem.IsWindows())
            {
                var security = file.GetAccessControl();
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    FileSystemRights.Read, AccessControlType.Allow));
                file.SetAccessControl(security);
            }
            else
            {
                File.SetUnixFileMode(file.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            }

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.ReadAsync(token));
        }

        Directory.CreateDirectory(Path.Combine(data.Paths.RootPath, ".git"));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.AcquireAsync(token));
    }

    private static async Task WriteFixtureAsync(string path, string json, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        await File.WriteAllBytesAsync(path, OperatingSystem.IsWindows()
            ? ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)
            : bytes, token);
    }
}
