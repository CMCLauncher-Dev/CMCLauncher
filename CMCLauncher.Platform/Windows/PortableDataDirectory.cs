namespace CMCLauncher;

/// <summary>
/// 可移植数据目录解析工具。
/// 用于在首选数据目录和备用数据目录之间选择可写的那个。
/// 本类被 WinUI 主进程和独立引导程序（bootstrapper）共用，
/// 引导程序不依赖平台程序集，因此此工具类不放在平台项目中。
/// </summary>
public static class PortableDataDirectory
{
    /// <summary>
    /// 解析可写的数据目录。
    /// 优先使用首选目录（preferred），若不可写则回退到备用目录（fallback）。
    /// </summary>
    /// <param name="preferred">首选数据目录路径（如用户自定义的便携目录）。</param>
    /// <param name="fallback">备用数据目录路径（如系统默认的应用数据目录）。</param>
    /// <returns>可写的数据目录路径。</returns>
    /// <exception cref="IOException">首选和备用目录均不可写时抛出。</exception>
    /// <exception cref="UnauthorizedAccessException">首选和备用目录均无写入权限时抛出。</exception>
    public static string Resolve(string preferred, string fallback)
    {
        try
        {
            // 验证首选目录是否可写，成功则直接返回
            VerifyWritable(preferred);
            return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 首选目录不可写（如路径不存在且无法创建、磁盘只读、权限不足），
            // 回退到备用目录。若备用目录也不可用，异常将向上传播。
            VerifyWritable(fallback);
            return fallback;
        }
    }

    /// <summary>
    /// 验证指定目录是否可写。
    /// 通过创建目录并写入一个临时探测文件来确认写入能力。
    /// 探测文件使用 DeleteOnClose 选项，关闭流时自动删除，不留残留。
    /// </summary>
    /// <param name="directory">要验证的目录路径。</param>
    /// <exception cref="IOException">目录无法创建或探测文件无法写入时抛出。</exception>
    /// <exception cref="UnauthorizedAccessException">无权限创建目录或写入文件时抛出。</exception>
    static void VerifyWritable(string directory)
    {
        // 确保目录存在（不存在则创建，已存在则无操作）
        Directory.CreateDirectory(directory);

        // 生成唯一的探测文件名（以 .cmcl-write- 前缀 + GUID 标识）
        var probe = Path.Combine(directory, ".cmcl-write-" + Guid.NewGuid().ToString("N"));

        // 创建探测文件流：
        // - FileMode.CreateNew：文件必须不存在，防止覆盖已有文件
        // - FileAccess.Write：仅写入权限
        // - FileShare.None：独占访问，不共享
        // - 缓冲区大小 1 字节：最小化 I/O
        // - FileOptions.DeleteOnClose：流关闭时自动删除文件，无需手动清理
        using (
            new FileStream(
                probe,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                1,
                FileOptions.DeleteOnClose
            )
        ) { }
        // using 块结束时流关闭，探测文件自动删除
    }
}
