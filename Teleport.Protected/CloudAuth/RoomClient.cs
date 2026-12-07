#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Teleport.CloudAuth
{
    /// <summary>
    /// 遥控房间的服务端状态码（与 XTeleport.CloudAuth 的 RoomStatuses 一一对应）。
    /// </summary>
    public static class RoomStatuses
    {
        public const string Ok = "ok";
        public const string InvalidRequest = "invalid_request";
        public const string FeatureDisabled = "feature_disabled";
        public const string Unauthorized = "unauthorized";
        public const string RoomsDisabled = "rooms_disabled";
        public const string RoomNotFound = "room_not_found";
        public const string WrongPassword = "wrong_password";
        public const string RoomRateLimited = "room_rate_limited";
        public const string RoomFull = "room_full";
        public const string RoomClosed = "room_closed";
        public const string InvalidToken = "invalid_token";
        public const string Kicked = "kicked";
        public const string NotOwner = "not_owner";
        public const string WorldMismatch = "world_mismatch";
        public const string CapacityReached = "capacity_reached";
        public const string TooManyRooms = "too_many_rooms";

        /// <summary>客户端本地状态：网络失败 / 服务端返回空。</summary>
        public const string Offline = "offline";
    }

    public static class RoomCommandKinds
    {
        /// <summary>集合：全房间传送到车头身边（客户端自己决定要不要走潜水包）。</summary>
        public const string Gather = "gather";

        /// <summary>传送到指定地图坐标。</summary>
        public const string TeleportToCoords = "tp_coords";

        /// <summary>传送到指定成员身边。</summary>
        public const string TeleportToMember = "tp_member";

        /// <summary>自动化 TP 脚本，payload 是步骤数组。</summary>
        public const string Script = "script";

        /// <summary>停止跟随 / 中止脚本。</summary>
        public const string Stop = "stop";

        /// <summary>聊天栏提示。</summary>
        public const string Announce = "announce";
    }

    public sealed class RoomMemberDto
    {
        public Guid MemberId { get; set; }
        public string CharacterName { get; set; } = "";
        public int WorldId { get; set; }
        public bool IsOwner { get; set; }
        public bool Online { get; set; }
        public bool Following { get; set; }
        public DateTimeOffset JoinedAt { get; set; }
        public DateTimeOffset LastSeenAt { get; set; }
    }

    public sealed class RoomLeaderPosition
    {
        public int TerritoryId { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    public sealed class RoomCommandDto
    {
        public long Seq { get; set; }
        public string Kind { get; set; } = "";
        /// <summary>原始 payload JSON 文本，由插件自己解析（SDK 不解读坐标含义）。</summary>
        public string PayloadJson { get; set; } = "{}";
        public string? IssuedByName { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
    }

    public sealed class RoomCreateResult
    {
        public string Status { get; set; } = RoomStatuses.Offline;
        public string? RoomCode { get; set; }
        public string? Name { get; set; }
        public string? OwnerToken { get; set; }
        public string? MemberToken { get; set; }
        public Guid? MemberId { get; set; }
        public string? CharacterName { get; set; }
        public int WorldId { get; set; }
        public int MemberLimit { get; set; }
        public long LatestSeq { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public string? Message { get; set; }

        public bool IsOk => Status == RoomStatuses.Ok;
    }

    public sealed class RoomJoinResult
    {
        public string Status { get; set; } = RoomStatuses.Offline;
        public string? RoomCode { get; set; }
        public string? Name { get; set; }
        public string? MemberToken { get; set; }
        public Guid? MemberId { get; set; }
        public int WorldId { get; set; }
        public long LatestSeq { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public RoomMemberDto[] Members { get; set; } = Array.Empty<RoomMemberDto>();
        public RoomLeaderPosition? Leader { get; set; }
        public string? Message { get; set; }

        public bool IsOk => Status == RoomStatuses.Ok;
    }

    public sealed class RoomPollResult
    {
        public string Status { get; set; } = RoomStatuses.Offline;
        public long Seq { get; set; }
        public long LatestSeq { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public RoomMemberDto[] Members { get; set; } = Array.Empty<RoomMemberDto>();
        public RoomLeaderPosition? Leader { get; set; }
        public RoomCommandDto[] Commands { get; set; } = Array.Empty<RoomCommandDto>();
        public string? Message { get; set; }

        public bool IsOk => Status == RoomStatuses.Ok;

        /// <summary>房间被关掉 / 到期 / 被踢，都属于「不用再轮询」的终止状态。</summary>
        public bool IsTerminal =>
            Status is RoomStatuses.RoomClosed or RoomStatuses.Kicked
                or RoomStatuses.InvalidToken or RoomStatuses.RoomsDisabled
                or RoomStatuses.FeatureDisabled or RoomStatuses.Unauthorized;
    }

    public sealed class RoomCommandResult
    {
        public string Status { get; set; } = RoomStatuses.Offline;
        public long Seq { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public string? Message { get; set; }

        public bool IsOk => Status == RoomStatuses.Ok;
    }

    public sealed class RoomSimpleResult
    {
        public string Status { get; set; } = RoomStatuses.Offline;
        public string? Message { get; set; }

        public bool IsOk => Status == RoomStatuses.Ok;
    }

    /// <summary>
    /// 遥控房间客户端。和 <see cref="CloudAuthClient"/> 一样刻意手写 JSON：
    /// 这个程序集会被 dotNET Reactor 混淆，反射序列化的属性名被改名就会静默失效。
    /// </summary>
    public sealed class RoomClient : IDisposable
    {
        /// <summary>
        /// 超时要比服务端长轮询的挂起时间（最多 20 秒）更长，
        /// 否则 poll 会先被 HttpClient 自己掐断，看起来像「连接房间服务失败」。
        /// </summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        private readonly HttpClient http;
        private bool disposed;

        public RoomClient(string baseUrl, TimeSpan? timeout = null)
        {
            BaseUrl = CloudAuthClient.NormalizeBaseUrl(baseUrl);
            http = new HttpClient
            {
                BaseAddress = new Uri(BaseUrl + "/", UriKind.Absolute),
                Timeout = timeout ?? DefaultTimeout
            };

            try
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("XTeleport-Plugin/1.0 (room)");
            }
            catch
            {
                // UA 只是方便服务端日志排查。
            }
        }

        public string BaseUrl { get; }

        public async Task<RoomCreateResult> CreateAsync(
            string installationId,
            string characterName,
            int worldId,
            int? territoryId,
            string password,
            string? name,
            int? memberLimit,
            CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer =>
            {
                writer.WriteString("installationId", installationId ?? string.Empty);
                writer.WriteString("characterName", characterName ?? string.Empty);
                writer.WriteNumber("worldId", worldId);
                RoomJson.WriteNullableNumber(writer, "territoryId", territoryId);
                writer.WriteString("password", password ?? string.Empty);
                RoomJson.WriteNullableString(writer, "name", name);
                RoomJson.WriteNullableNumber(writer, "memberLimit", memberLimit);
            });

            using var document = await PostAsync("v1/room/create", payload, cancellationToken).ConfigureAwait(false);
            if (document is null)
                return new RoomCreateResult { Status = RoomStatuses.Offline, Message = "连不上授权服务器。" };

            var root = document.RootElement;
            return new RoomCreateResult
            {
                Status = RoomJson.Str(root, "status") ?? RoomStatuses.Offline,
                RoomCode = RoomJson.Str(root, "roomCode"),
                Name = RoomJson.Str(root, "name"),
                OwnerToken = RoomJson.Str(root, "ownerToken"),
                MemberToken = RoomJson.Str(root, "memberToken"),
                MemberId = RoomJson.Guid(root, "memberId"),
                CharacterName = RoomJson.Str(root, "characterName"),
                WorldId = RoomJson.Int(root, "worldId") ?? 0,
                MemberLimit = RoomJson.Int(root, "memberLimit") ?? 0,
                LatestSeq = RoomJson.Long(root, "latestSeq") ?? 0,
                ExpiresAt = RoomJson.Time(root, "expiresAt"),
                Message = RoomJson.Str(root, "message")
            };
        }

        public async Task<RoomJoinResult> JoinAsync(
            string installationId,
            string roomCode,
            string password,
            string characterName,
            int worldId,
            int? territoryId,
            CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer =>
            {
                writer.WriteString("installationId", installationId ?? string.Empty);
                writer.WriteString("roomCode", roomCode ?? string.Empty);
                writer.WriteString("password", password ?? string.Empty);
                writer.WriteString("characterName", characterName ?? string.Empty);
                writer.WriteNumber("worldId", worldId);
                RoomJson.WriteNullableNumber(writer, "territoryId", territoryId);
            });

            using var document = await PostAsync("v1/room/join", payload, cancellationToken).ConfigureAwait(false);
            if (document is null)
                return new RoomJoinResult { Status = RoomStatuses.Offline, Message = "连不上授权服务器。" };

            var root = document.RootElement;
            return new RoomJoinResult
            {
                Status = RoomJson.Str(root, "status") ?? RoomStatuses.Offline,
                RoomCode = RoomJson.Str(root, "roomCode"),
                Name = RoomJson.Str(root, "name"),
                MemberToken = RoomJson.Str(root, "memberToken"),
                MemberId = RoomJson.Guid(root, "memberId"),
                WorldId = RoomJson.Int(root, "worldId") ?? 0,
                LatestSeq = RoomJson.Long(root, "latestSeq") ?? 0,
                ExpiresAt = RoomJson.Time(root, "expiresAt"),
                Members = RoomJson.Members(root),
                Leader = RoomJson.Leader(root),
                Message = RoomJson.Str(root, "message")
            };
        }

        /// <summary>
        /// 拉一次房间状态。<paramref name="since"/> 为空表示只看成员列表、不要历史指令
        /// （刚加入时必须这么拉，否则会把房间建好以来的所有 TP 指令补执行一遍）。
        /// </summary>
        public async Task<RoomPollResult> PollAsync(
            string memberToken,
            long? since,
            int waitSeconds,
            RoomLeaderPosition? position,
            bool? following,
            CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer =>
            {
                writer.WriteString("memberToken", memberToken ?? string.Empty);
                RoomJson.WriteNullableNumber(writer, "since", since);
                if (waitSeconds > 0)
                    writer.WriteNumber("waitSeconds", waitSeconds);
                else
                    writer.WriteNull("waitSeconds");

                if (position is null)
                {
                    writer.WriteNull("position");
                }
                else
                {
                    writer.WriteStartObject("position");
                    writer.WriteNumber("territoryId", position.TerritoryId);
                    writer.WriteNumber("x", position.X);
                    writer.WriteNumber("y", position.Y);
                    writer.WriteNumber("z", position.Z);
                    writer.WriteEndObject();
                }

                if (following.HasValue)
                    writer.WriteBoolean("following", following.Value);
                else
                    writer.WriteNull("following");
            });

            // 长轮询要留出比服务端挂起时间更长的超时，否则会被 HttpClient 自己掐断。
            using var document = await PostAsync("v1/room/poll", payload, cancellationToken).ConfigureAwait(false);
            if (document is null)
                return new RoomPollResult { Status = RoomStatuses.Offline, Message = "连接房间服务失败。" };

            var root = document.RootElement;
            return new RoomPollResult
            {
                Status = RoomJson.Str(root, "status") ?? RoomStatuses.Offline,
                Seq = RoomJson.Long(root, "seq") ?? 0,
                LatestSeq = RoomJson.Long(root, "latestSeq") ?? 0,
                ExpiresAt = RoomJson.Time(root, "expiresAt"),
                Members = RoomJson.Members(root),
                Leader = RoomJson.Leader(root),
                Commands = RoomJson.Commands(root),
                Message = RoomJson.Str(root, "message")
            };
        }

        public async Task<RoomCommandResult> SendCommandAsync(
            string ownerToken,
            string kind,
            string payloadJson,
            CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer =>
            {
                writer.WriteString("ownerToken", ownerToken ?? string.Empty);
                writer.WriteString("kind", kind ?? string.Empty);
                writer.WritePropertyName("payload");
                if (string.IsNullOrWhiteSpace(payloadJson))
                    writer.WriteRawValue("{}", skipInputValidation: true);
                else
                    writer.WriteRawValue(payloadJson, skipInputValidation: true);
            });

            using var document = await PostAsync("v1/room/command", payload, cancellationToken).ConfigureAwait(false);
            if (document is null)
                return new RoomCommandResult { Status = RoomStatuses.Offline, Message = "连接房间服务失败。" };

            var root = document.RootElement;
            return new RoomCommandResult
            {
                Status = RoomJson.Str(root, "status") ?? RoomStatuses.Offline,
                Seq = RoomJson.Long(root, "seq") ?? 0,
                ExpiresAt = RoomJson.Time(root, "expiresAt"),
                Message = RoomJson.Str(root, "message")
            };
        }

        public async Task<RoomSimpleResult> LeaveAsync(string memberToken, CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer => writer.WriteString("memberToken", memberToken ?? string.Empty));
            return await SimpleAsync("v1/room/leave", payload, cancellationToken).ConfigureAwait(false);
        }

        public async Task<RoomSimpleResult> CloseAsync(string ownerToken, CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer => writer.WriteString("ownerToken", ownerToken ?? string.Empty));
            return await SimpleAsync("v1/room/close", payload, cancellationToken).ConfigureAwait(false);
        }

        public async Task<RoomSimpleResult> KickAsync(
            string ownerToken,
            Guid memberId,
            CancellationToken cancellationToken = default)
        {
            var payload = RoomJson.Build(writer =>
            {
                writer.WriteString("ownerToken", ownerToken ?? string.Empty);
                writer.WriteString("memberId", memberId.ToString("D"));
            });
            return await SimpleAsync("v1/room/kick", payload, cancellationToken).ConfigureAwait(false);
        }

        private async Task<RoomSimpleResult> SimpleAsync(
            string path,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            using var document = await PostAsync(path, payload, cancellationToken).ConfigureAwait(false);
            if (document is null)
                return new RoomSimpleResult { Status = RoomStatuses.Offline, Message = "连接房间服务失败。" };

            var root = document.RootElement;
            return new RoomSimpleResult
            {
                Status = RoomJson.Str(root, "status") ?? RoomStatuses.Offline,
                Message = RoomJson.Str(root, "message")
            };
        }

        private async Task<JsonDocument?> PostAsync(
            string path,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try
            {
                using var content = new ByteArrayContent(payload);
                content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

                using var response = await http.PostAsync(path, content, cancellationToken).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(body))
                    return null;

                return JsonDocument.Parse(body);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 房间功能不能因为一次网络抖动把插件线程炸掉，所有异常统一转成 offline。
                return null;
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

    internal static class RoomJson
    {
        private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

        public static byte[] Build(Action<Utf8JsonWriter> writeBody)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                writer.WriteStartObject();
                writeBody(writer);
                writer.WriteEndObject();
            }

            return stream.ToArray();
        }

        public static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                writer.WriteNull(name);
            else
                writer.WriteString(name, value);
        }

        public static void WriteNullableNumber(Utf8JsonWriter writer, string name, int? value)
        {
            if (value.HasValue)
                writer.WriteNumber(name, value.Value);
            else
                writer.WriteNull(name);
        }

        public static void WriteNullableNumber(Utf8JsonWriter writer, string name, long? value)
        {
            if (value.HasValue)
                writer.WriteNumber(name, value.Value);
            else
                writer.WriteNull(name);
        }

        public static string? Str(JsonElement root, string name)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var property))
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

        public static int? Int(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number)
                return null;

            return property.TryGetInt32(out var value) ? value : null;
        }

        public static long? Long(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number)
                return null;

            return property.TryGetInt64(out var value) ? value : null;
        }

        public static bool? Bool(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var property))
                return null;

            return property.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            };
        }

        public static Guid? Guid(JsonElement root, string name)
        {
            var raw = Str(root, name);
            return System.Guid.TryParse(raw, out var value) ? value : null;
        }

        public static DateTimeOffset? Time(JsonElement root, string name)
        {
            var raw = Str(root, name);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            return DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var value)
                ? value
                : null;
        }

        public static RoomMemberDto[] Members(JsonElement root)
        {
            if (!root.TryGetProperty("members", out var array) || array.ValueKind != JsonValueKind.Array)
                return Array.Empty<RoomMemberDto>();

            var list = new List<RoomMemberDto>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                list.Add(new RoomMemberDto
                {
                    MemberId = Guid(item, "memberId") ?? System.Guid.Empty,
                    CharacterName = Str(item, "characterName") ?? "",
                    WorldId = Int(item, "worldId") ?? 0,
                    IsOwner = Bool(item, "isOwner") ?? false,
                    Online = Bool(item, "online") ?? false,
                    Following = Bool(item, "following") ?? false,
                    JoinedAt = Time(item, "joinedAt") ?? default,
                    LastSeenAt = Time(item, "lastSeenAt") ?? default
                });
            }

            return list.ToArray();
        }

        public static RoomLeaderPosition? Leader(JsonElement root)
        {
            if (!root.TryGetProperty("leader", out var leader) || leader.ValueKind != JsonValueKind.Object)
                return null;

            var territory = Int(leader, "territoryId");
            if (territory is null or <= 0)
                return null;

            return new RoomLeaderPosition
            {
                TerritoryId = territory.Value,
                X = (float)(ReadDouble(leader, "x") ?? 0),
                Y = (float)(ReadDouble(leader, "y") ?? 0),
                Z = (float)(ReadDouble(leader, "z") ?? 0),
                UpdatedAt = Time(leader, "updatedAt") ?? default
            };
        }

        public static RoomCommandDto[] Commands(JsonElement root)
        {
            if (!root.TryGetProperty("commands", out var array) || array.ValueKind != JsonValueKind.Array)
                return Array.Empty<RoomCommandDto>();

            var list = new List<RoomCommandDto>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                string payloadJson = "{}";
                if (item.TryGetProperty("payload", out var payload))
                    payloadJson = payload.GetRawText();

                list.Add(new RoomCommandDto
                {
                    Seq = Long(item, "seq") ?? 0,
                    Kind = Str(item, "kind") ?? "",
                    PayloadJson = payloadJson,
                    IssuedByName = Str(item, "issuedByName"),
                    CreatedAt = Time(item, "createdAt") ?? default,
                    ExpiresAt = Time(item, "expiresAt") ?? default
                });
            }

            return list.ToArray();
        }

        private static double? ReadDouble(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number)
                return null;

            return property.TryGetDouble(out var value) ? value : null;
        }
    }
}
