using System.Security.Cryptography;
using System.Text.Json;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public sealed record LoadResult(
    bool Success,
    GameConfig? Config,
    byte[] NormalForm,
    string ContentHash,
    IReadOnlyList<string> Errors)
{
    public static LoadResult Fail(string error) =>
        new(false, null, [], "", [error]);
}

// 配置加载与规范化，AgaJson产出的归一化字节是内容寻址的唯一依据，content_hash据此做经验隔离与回滚
public static class ConfigLoader
{
    public static LoadResult Load(string path)
    {
        if (!File.Exists(path))
        {
            return LoadResult.Fail($"配置文件不存在: {path}");
        }

        string text;
        try
        {
            text = ReadText(path);
        }
        catch (IOException e)
        {
            return LoadResult.Fail($"读取失败: {e.Message}");
        }

        GameConfig? config;
        try
        {
            config = AgaJson.ParseConfig(text);
        }
        catch (JsonException e)
        {
            return LoadResult.Fail($"JSON 解析失败: {e.Message}");
        }

        if (config is null)
        {
            return LoadResult.Fail("配置为空");
        }

        byte[] normalForm = Normalize(config);
        return new LoadResult(true, config, normalForm, Hash(normalForm), []);
    }

    public static byte[] Normalize(GameConfig config) => AgaJson.SerializeConfig(config);

    public static byte[] Normalize(BuildManifest manifest) => AgaJson.SerializeManifest(manifest);

    public static string Hash(byte[] bytes) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string ReadText(string path) => File.ReadAllText(path);
}
