// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 运行时归档测试：验证 RuntimeArchive.Extract 的 TAR 归档解压逻辑，
// 覆盖以下场景：
//   1. 正常解压：文件内容正确，且非 Windows 平台保留可执行权限；
//   2. 条目数量上限：超过 maxEntries 限制时拒绝解压；
//   3. 路径穿越攻击：归档内含 "../" 路径的条目时拒绝解压；
//   4. 符号链接：归档内含符号链接条目时拒绝解压；
//   5. 取消令牌：传入已取消的 CancellationToken 时抛出 OperationCanceledException。
//
// Runtime archive tests: verify RuntimeArchive.Extract TAR extraction logic,
// covering the following scenarios:
//   1. Normal extraction: file contents are correct, and executable
//      permissions are preserved on non-Windows platforms;
//   2. Entry count limit: extraction is rejected when maxEntries is exceeded;
//   3. Path traversal attack: extraction is rejected when the archive
//      contains entries with "../" paths;
//   4. Symbolic links: extraction is rejected when the archive contains
//      symbolic link entries;
//   5. Cancellation token: an already-cancelled CancellationToken causes
//      an OperationCanceledException to be thrown.
// ============================================================================

using System.Formats.Tar;
using System.IO.Compression;
using CMCLauncher;

// 运行时归档测试类：提供 Run 入口方法，依次执行上述全部测试场景。
// Runtime archive test class: provides the Run entry method that executes
// all of the test scenarios above in sequence.
static class RuntimeArchiveTests
{
    // 测试入口：在指定根目录下创建测试归档并依次验证各场景。
    // 全部场景通过后打印 PASS 信息；任一场景失败则抛出异常。
    // Test entry point: creates a test archive under the given root directory
    // and verifies each scenario in sequence. Prints a PASS message when all
    // scenarios succeed; throws an exception if any scenario fails.
    public static async Task Run(string root)
    {
        // 测试归档文件路径（TAR.GZ 格式）。
        // Path of the test archive file (TAR.GZ format).
        var archive = Path.Combine(root, "runtime.tar.gz");
        // 场景 1a：写入一个常规文件条目 "jdk/bin/java"（内容为 "runtime"）。
        // Scenario 1a: write a regular file entry "jdk/bin/java"
        // (contents: "runtime").
        await Write(archive, "jdk/bin/java", false);
        // 场景 1b：正常解压到 runtime-ok 目录，maxEntries 上限为 100。
        // Scenario 1b: extract normally into the runtime-ok directory with a
        // maxEntries limit of 100.
        var extracted = Path.Combine(root, "runtime-ok");
        await RuntimeArchive.Extract(archive, extracted, true, 100, default);
        // 场景 1c：校验解压后的文件内容与归档写入的内容一致。
        // Scenario 1c: verify the extracted file contents match what was
        // written into the archive.
        if (await File.ReadAllTextAsync(Path.Combine(extracted, "jdk/bin/java")) != "runtime")
            throw new Exception("Runtime contents");
        // 场景 1d：非 Windows 平台下校验可执行权限（UserExecute）被保留。
        // Windows 没有 Unix 权限位，因此跳过该检查。
        // Scenario 1d: on non-Windows platforms, verify the executable
        // permission (UserExecute) is preserved. Windows has no Unix
        // permission bits, so this check is skipped there.
        if (
            !OperatingSystem.IsWindows()
            && (
                File.GetUnixFileMode(Path.Combine(extracted, "jdk/bin/java"))
                & UnixFileMode.UserExecute
            ) == 0
        )
            throw new Exception("Runtime execute permission");
        // 场景 2：条目数量上限测试。归档含 2 个条目，但 maxEntries 设为 2
        // 时解压应被拒绝（超出上限）。
        // Scenario 2: entry count limit test. The archive contains 2 entries,
        // but extraction with maxEntries set to 2 should be rejected
        // (limit exceeded).
        await Rejected(() =>
            RuntimeArchive.Extract(archive, Path.Combine(root, "runtime-limit"), true, 2, default)
        );
        // 场景 3a：向归档追加一个路径穿越条目 "../outside"。
        // Scenario 3a: append a path traversal entry "../outside" to the
        // archive.
        await Write(archive, "../outside", false);
        // 场景 3b：含路径穿越条目的归档解压应被拒绝。
        // Scenario 3b: extraction of an archive containing a path traversal
        // entry should be rejected.
        await Rejected(() =>
            RuntimeArchive.Extract(
                archive,
                Path.Combine(root, "runtime-traversal"),
                true,
                100,
                default
            )
        );
        // 场景 4a：向归档追加一个符号链接条目 "jdk/link"。
        // Scenario 4a: append a symbolic link entry "jdk/link" to the
        // archive.
        await Write(archive, "jdk/link", true);
        // 场景 4b：含符号链接条目的归档解压应被拒绝。
        // Scenario 4b: extraction of an archive containing a symbolic link
        // entry should be rejected.
        await Rejected(() =>
            RuntimeArchive.Extract(archive, Path.Combine(root, "runtime-link"), true, 100, default)
        );
        // 场景 5a：创建一个已取消的 CancellationTokenSource。
        // Scenario 5a: create an already-cancelled CancellationTokenSource.
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            // 场景 5b：使用已取消的令牌解压，应抛出 OperationCanceledException。
            // 若未抛出（正常完成），则说明取消被忽略，测试失败。
            // Scenario 5b: extract using the cancelled token; an
            // OperationCanceledException should be thrown. If it completes
            // normally, the cancellation was ignored and the test fails.
            await RuntimeArchive.Extract(
                archive,
                Path.Combine(root, "runtime-cancel"),
                true,
                100,
                cancelled.Token
            );
            throw new Exception("Runtime cancellation ignored");
        }
        catch (OperationCanceledException) { }
        // 全部场景通过，打印 PASS 信息。
        // All scenarios passed; print the PASS message.
        Console.WriteLine(
            "PASS runtime TAR extraction, permissions, bounds, traversal, links and cancellation"
        );
    }

    // 向 TAR.GZ 归档追加一个条目。
    // Appends an entry to a TAR.GZ archive.
    // path: 归档文件路径；name: 条目名称；link: 是否为符号链接条目。
    // 常规文件条目内容为 "runtime"，符号链接条目指向 "../../outside"。
    // 条目权限统一设为 UserRead | UserWrite | UserExecute。
    // Appends an entry to a TAR.GZ archive.
    // path: archive file path; name: entry name; link: whether the entry is
    // a symbolic link. Regular file entries contain "runtime"; symbolic link
    // entries point to "../../outside". Entry permissions are uniformly set
    // to UserRead | UserWrite | UserExecute.
    static async Task Write(string path, string name, bool link)
    {
        // 创建（或覆盖）归档文件。
        // Create (or overwrite) the archive file.
        await using var file = File.Create(path);
        // 在文件流上包装 GZip 压缩流（最快压缩级别）。
        // Wrap the file stream with a GZip compression stream (fastest level).
        await using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        // 在 GZip 流上创建 TAR 写入器。
        // Create a TAR writer on top of the GZip stream.
        await using var writer = new TarWriter(gzip);
        // 创建 Pax 格式 TAR 条目：符号链接或常规文件。
        // Create a Pax-format TAR entry: symbolic link or regular file.
        var entry = new PaxTarEntry(
            link ? TarEntryType.SymbolicLink : TarEntryType.RegularFile,
            name
        )
        {
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
        };
        if (link)
            // 符号链接条目：链接目标指向归档外的路径（用于测试拒绝逻辑）。
            // Symbolic link entry: the link target points outside the archive
            // (used to test the rejection logic).
            entry.LinkName = "../../outside";
        else
            // 常规文件条目：数据流为 "runtime" 字节。
            // Regular file entry: the data stream is the "runtime" bytes.
            entry.DataStream = new MemoryStream("runtime"u8.ToArray());
        // 将条目写入归档。
        // Write the entry into the archive.
        await writer.WriteEntryAsync(entry);
    }

    // 断言给定的异步操作被拒绝（抛出 IOException、ArgumentException
    // 或消息为 "文件路径不安全" 的异常）。
    // 若操作正常完成或抛出其他异常，则测试失败。
    // Asserts that the given async action is rejected (throws an IOException,
    // an ArgumentException, or an exception whose message is
    // "文件路径不安全" / "unsafe file path").
    // If the action completes normally or throws any other exception, the
    // test fails.
    static async Task Rejected(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (IOException)
        {
            // 以 IOException 拒绝：视为预期行为。
            // Rejected with an IOException: treated as expected behavior.
            return;
        }
        catch (ArgumentException)
        {
            // 以 ArgumentException 拒绝：视为预期行为。
            // Rejected with an ArgumentException: treated as expected behavior.
            return;
        }
        catch (Exception ex) when (ex.Message == "文件路径不安全")
        {
            // 以 "文件路径不安全" 异常拒绝：视为预期行为。
            // Rejected with an "unsafe file path" exception: treated as
            // expected behavior.
            return;
        }
        // 操作未被拒绝（正常完成或抛出非预期异常）：测试失败。
        // The action was not rejected (completed normally or threw an
        // unexpected exception): the test fails.
        throw new Exception("Unsafe runtime archive accepted");
    }
}
