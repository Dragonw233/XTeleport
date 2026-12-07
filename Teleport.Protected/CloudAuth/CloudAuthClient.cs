#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Teleport.CloudAuth
{
    /// <summary>
    /// /v1/register 客户端。
    ///
    /// 这里刻意不使用 System.Text.Json 的反射序列化：本程序集会被 dotNET Reactor 混淆，
    /// 手写 JSON 读写可以把「属性名被改名 / 裁剪」这类问题彻底排除掉。
    /// </summary>
    public sealed class CloudAuthClient : IDisposable
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(6);

        private readonly HttpClient http;
        private bool disposed;

        public CloudAuthClient(string baseUrl, TimeSpan? timeout = null)
        {
            BaseUrl = NormalizeBaseUrl(baseUrl);
            http = new HttpClient
            {
                BaseAddress = new Uri(BaseUrl + "/", UriKind.Absolute),
                Timeout = timeout ?? DefaultTimeout
            };

            try
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("XTeleport-Plugin/1.0");
            }
            catch
            {
                // UA 头只是方便服务端日志排查，写不进去也不该影响授权流程。
            }
        }

        /// <summary>规范化后的基地址，末尾一定不带斜杠。用于判断配置是否变化。</summary>
        public string BaseUrl { get; }

        public static string NormalizeBaseUrl(string? baseUrl)
        {
            var value = (baseUrl ?? string.Empty).Trim();
            if (value.Length == 0)
                return "http://localhost:5135";

            if (!value.Contains("://", StringComparison.Ordinal))
                value = "http://" + value;

            return value.TrimEnd('/');
        }

        /// <summary>
        /// 上报一次（自动注册 / 心跳）。任何异常都转成 status 字符串返回，不向上抛：
        /// 调用方在游戏线程里，异常会把 Dalamud 插件的 Hook 直接炸掉。
        /// </summary>
        public async Task<RegisterResponseDto> RegisterAsync(
            RegisterRequestDto request,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            if (request is null)
                return RegisterResponseDto.Fail(CloudAuthStatuses.InvalidRequest, "请求内容为空。");

            if (string.IsNullOrWhiteSpace(request.InstallationId))
                return RegisterResponseDto.Fail(CloudAuthStatuses.InvalidRequest, "installationId 未初始化。");

            byte[] payload;
            try
            {
                payload = CloudAuthJson.BuildRegisterPayload(request);
            }
            catch (Exception ex)
            {
                return RegisterResponseDto.Fail(CloudAuthStatuses.InvalidRequest, $"请求序列化失败：{ex.Message}");
            }

            try
            {
                using var content = new ByteArrayContent(payload);
                content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

                using var response = await http.PostAsync("v1/register", content, cancellationToken)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(body))
                    return RegisterResponseDto.Fail(CloudAuthStatuses.Offline, $"服务端返回空内容（HTTP {(int)response.StatusCode}）。");

                var parsed = CloudAuthJson.ParseRegisterResponse(body);
                if (parsed is null)
                    return RegisterResponseDto.Fail(CloudAuthStatuses.Offline,
                        $"服务端返回内容无法解析（HTTP {(int)response.StatusCode}）。");

                return parsed;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // HttpClient 的超时同样是 OperationCanceledException，这里要和「真被取消」区分开。
                return RegisterResponseDto.Fail(CloudAuthStatuses.Timeout, "连接授权服务器超时。");
            }
            catch (HttpRequestException ex)
            {
                return RegisterResponseDto.Fail(CloudAuthStatuses.Offline, $"连不上授权服务器：{ex.Message}");
            }
            catch (Exception ex)
            {
                return RegisterResponseDto.Fail(CloudAuthStatuses.Offline, $"授权请求异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 换一个 6 位验证码。失败时返回带 Message 的空结果，调用方据此提示玩家手填。
        /// </summary>
        public async Task<SelfCodeResult> RequestSelfCodeAsync(
            string characterName,
            int worldId,
            string? machineCode,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            if (string.IsNullOrWhiteSpace(characterName) || worldId <= 0)
                return new SelfCodeResult { Message = "还没取到角色信息，先进游戏再点一次。" };

            var payload = CloudAuthJson.BuildSelfCodePayload(characterName, worldId, machineCode);

            try
            {
                using var content = new ByteArrayContent(payload);
                content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

                using var response = await http.PostAsync("v1/self/code", content, cancellationToken)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(body))
                    return new SelfCodeResult { Message = $"服务端返回空内容（HTTP {(int)response.StatusCode}）。" };

                return CloudAuthJson.ParseSelfCodeResult(body)
                       ?? new SelfCodeResult { Message = "验证码返回内容无法解析。" };
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new SelfCodeResult { Message = "连授权服务器超时。" };
            }
            catch (Exception ex)
            {
                return new SelfCodeResult { Message = $"连接授权服务器失败：{ex.Message}" };
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            http.Dispose();
        }
    }

    internal static class CloudAuthJson
    {
        private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

        public static byte[] BuildSelfCodePayload(string characterName, int worldId, string? machineCode)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("characterName", characterName);
                writer.WriteNumber("worldId", worldId);
                writer.WriteString("machineCodeSuffix", Suffix(machineCode, 8));
                writer.WriteEndObject();
            }

            return stream.ToArray();
        }

        public static SelfCodeResult? ParseSelfCodeResult(string body)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                return new SelfCodeResult
                {
                    Code = ReadString(root, "code"),
                    ExpiresAt = ReadDateTimeOffset(root, "expiresAt"),
                    Message = ReadString(root, "message")
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>取机器码的最后 n 位（服务端只存后缀，不存完整指纹）。</summary>
        public static string Suffix(string? value, int length)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var trimmed = value.Trim();
            return trimmed.Length <= length ? trimmed : trimmed[^length..];
        }

        public static byte[] BuildRegisterPayload(RegisterRequestDto request)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("installationId", request.InstallationId ?? string.Empty);
                WriteNullableString(writer, "deviceFingerprintHash", request.DeviceFingerprintHash);
                writer.WriteString("productKey",
                    string.IsNullOrWhiteSpace(request.ProductKey) ? "xteleport" : request.ProductKey);

                var account = request.GameAccount;
                if (account is null)
                {
                    writer.WriteNull("gameAccount");
                }
                else
                {
                    writer.WriteStartObject("gameAccount");
                    WriteNullableString(writer, "characterName", account.CharacterName);
                    WriteNullableNumber(writer, "worldId", account.WorldId);
                    WriteNullableString(writer, "worldName", account.WorldName);
                    WriteNullableNumber(writer, "territoryId", account.TerritoryId);
                    WriteNullableString(writer, "contentIdHash", account.ContentIdHash);
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            return stream.ToArray();
        }

        public static RegisterResponseDto? ParseRegisterResponse(string body)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                var response = new RegisterResponseDto
                {
                    Status = ReadString(root, "status") ?? CloudAuthStatuses.Unknown,
                    PlayerName = ReadString(root, "playerName"),
                    LicenseId = ReadString(root, "licenseId"),
                    Message = ReadString(root, "message"),
                    Features = ReadStringArray(root, "features"),
                    Products = ReadStringArray(root, "products"),
                    ExpiresAt = ReadDateTimeOffset(root, "expiresAt")
                };

                if (string.IsNullOrWhiteSpace(response.Status))
                    response.Status = CloudAuthStatuses.Unknown;

                return response;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
                writer.WriteNull(name);
            else
                writer.WriteString(name, value);
        }

        private static void WriteNullableNumber(Utf8JsonWriter writer, string name, int? value)
        {
            if (value.HasValue)
                writer.WriteNumber(name, value.Value);
            else
                writer.WriteNull(name);
        }

        private static string? ReadString(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var property))
                return null;

            return property.ValueKind switch
            {
                JsonValueKind.String => property.GetString(),
                JsonValueKind.Number => property.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }

        /// <summary>
        /// 解析 ISO-8601 时间。服务端用 System.Text.Json 序列化 DateTimeOffset，
        /// 老服务端不返回这个字段时返回 null（客户端要能容忍，别把「没有到期时间」当成错误）。
        /// </summary>
        private static DateTimeOffset? ReadDateTimeOffset(JsonElement root, string name)
        {
            var raw = ReadString(root, name);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var value)
                ? value
                : null;
        }

        private static string[] ReadStringArray(JsonElement root, string name)        {
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            var values = new List<string>();
            foreach (var item in property.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;

                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    values.Add(value.Trim());
            }

            return values.ToArray();
        }
    }
}
