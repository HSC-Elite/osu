// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics.CodeAnalysis;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Game.Beatmaps.Legacy;
using osu.Game.Online.API;
using osu.Game.Online.Multiplayer;
using osu.Game.Tournament.StableClient.Protocol;

namespace osu.Game.Tournament.StableClient
{
    /// <summary>
    /// 模拟 osu!stable 的 Bancho 客户端实现，支持锦标赛多重登录。
    /// </summary>
    public partial class StableBanchoClient : Component, IDisposable
    {
        public string Username { get; private set; } = string.Empty;
        private string passwordHash = string.Empty;
        private string clientHashes = string.Empty;
        private string? version;
        private readonly string endpoint;
        private readonly string? endpointHost;
        private readonly bool allowInsecureEndpoint;

        private string? token;
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> initializationSource = new TaskCompletionSource<bool>();
        private readonly SemaphoreSlim requestSemaphore = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<int, string> knownUsernames = new ConcurrentDictionary<int, string>();
        private Task? pollTask;
        private int disposeState;
        private int? localUserId;

        public event Action<int>? OnLoginSuccess;
        public event Action<bReplayFrameBundle>? OnReplayFramesReceived;
        public event Action<MultiplayerMatch>? OnMatchCreated;
        public event Action<MultiplayerMatch>? OnMatchUpdated;
        public event Action? OnMatchComplete;
        public event Action<int>? OnMatchDisbanded;
        public event Action<StableUserStatus>? OnUserStatusChanged;
        public event Action<bMessage>? OnMessageReceived;
        public event Action<int>? OnSpectatorJoined;
        public event Action<int>? OnSpectatorLeft;
        public event Action<int>? OnFellowSpectatorJoined;
        public event Action<int>? OnFellowSpectatorLeft;
        public event Action<int>? OnSpectatorCantSpectate;

        public int? LocalUserId => localUserId;

        public StableBanchoClient(string clientHashes = "", string version = "", string? endpoint = null)
        {
            this.clientHashes = string.IsNullOrEmpty(clientHashes)
                ? Environment.GetEnvironmentVariable("OSU_TOURNAMENT_BANCHO_CLIENT_HASHES") ?? string.Empty
                : clientHashes;
            this.version = string.IsNullOrEmpty(version)
                ? Environment.GetEnvironmentVariable("OSU_TOURNAMENT_BANCHO_VERSION")
                : version;
            this.endpoint = endpoint
                            ?? Environment.GetEnvironmentVariable("OSU_TOURNAMENT_BANCHO_ENDPOINT")
                            ?? "https://c.ppy.sh";
            allowInsecureEndpoint = Uri.TryCreate(this.endpoint, UriKind.Absolute, out var endpointUri)
                                    && endpointUri.Scheme == Uri.UriSchemeHttp
                                    && endpointUri.IsLoopback;
            endpointHost = Environment.GetEnvironmentVariable("OSU_TOURNAMENT_BANCHO_HOST");
        }

        [BackgroundDependencyLoader]
        private void load(IAPIProvider api)
        {
            Task.Run(async () =>
            {
                try
                {
                    if (string.IsNullOrEmpty(version))
                    {
                        var info = await new StableVersionManager(api).GetLatestVersionAsync().ConfigureAwait(false);

                        if (info != null)
                        {
                            version = info.Version;
                            if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(clientHashes))
                                clientHashes = HardwareIdentification.GenerateClientHashes(info.FileHash);
                        }
                    }

                    if (string.IsNullOrEmpty(clientHashes))
                    {
                        if (OperatingSystem.IsWindows())
                            clientHashes = HardwareIdentification.GenerateClientHashes();
                        else if (string.IsNullOrEmpty(clientHashes))
                            throw new InvalidOperationException("ClientHashes must be provided on non-Windows platforms.");
                    }

                    initializationSource.TrySetResult(true);
                }
                catch (Exception e)
                {
                    initializationSource.TrySetException(e);
                }
            });
        }

        public async Task<bool> ConnectAsync(string username, string passwordHash)
        {
            if (IsDisposing)
                return false;

            Username = username;
            this.passwordHash = passwordHash;
            token = null;
            localUserId = null;

            try
            {
                // 等待 load 中的异步初始化完成
                await initializationSource.Task.ConfigureAwait(false);

                await loginAsync().ConfigureAwait(false);

                if (!HasSuccessfulLogin(localUserId, token))
                {
                    token = null;
                    localUserId = null;
                    throw new InvalidOperationException("Stable Bancho login was rejected or returned no session token.");
                }

                Logger.Log($"StableClient [{Username}] logged in.");
                if (pollTask == null || pollTask.IsCompleted)
                    pollTask = Task.Run(pollLoop, cts.Token);
                return true;
            }
            catch (Exception e)
            {
                token = null;
                localUserId = null;

                if (IsShuttingDown(e))
                    return false;

                Logger.Error(e, $"StableClient [{Username}] connection/initialization failed.");
                return false;
            }
        }

        internal static bool HasSuccessfulLogin(int? userId, string? token) => userId is > 0 && !string.IsNullOrEmpty(token);

        public void JoinLobby()
        {
            sendEmptyPacket(PacketType.Osu_LobbyJoin).FireAndForget();
            sendStringPacket(PacketType.Osu_ChannelJoin, "#lobby").FireAndForget();
        }

        public void PartLobby()
        {
            sendEmptyPacket(PacketType.Osu_LobbyPart).FireAndForget();
            sendStringPacket(PacketType.Osu_ChannelLeave, "#lobby").FireAndForget();
        }

        public void SpecialJoinMatchChannel(int matchId) => sendPacket(PacketType.Osu_SpecialJoinMatchChannel, matchId).FireAndForget();

        private async Task loginAsync()
        {
            int utcOffset = (int)DateTimeOffset.Now.Offset.TotalHours;
            byte[] loginPayload = CreateLoginPayload(Username, passwordHash, version!, utcOffset, clientHashes);

            await performRequestAsync(loginPayload, includeTokenHeader: false, includeVersionHeader: true, updateTokenFromResponse: true).ConfigureAwait(false);
        }

        internal static byte[] CreateLoginPayload(string username, string passwordHash, string version, int utcOffset, string clientHashes)
        {
            using var ms = new MemoryStream();

            using (var writer = new StreamWriter(ms, new UTF8Encoding(false), leaveOpen: true))
            {
                writer.NewLine = "\n";
                writer.WriteLine(username);
                writer.WriteLine(passwordHash);
                writer.WriteLine($"{version}|{utcOffset}|0|{clientHashes}|0");
                writer.Flush();
            }

            return ms.ToArray();
        }

        private async Task pollLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (string.IsNullOrEmpty(token))
                    {
                        await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                        continue;
                    }

                    await sendEmptyPacket(PacketType.Osu_Pong).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    if (!IsShuttingDown(e))
                        Logger.Error(e, "Bancho poll error");
                }

                try
                {
                    await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void parsePackets(BinaryReader reader)
        {
            while (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                short packetId = reader.ReadInt16();
                reader.ReadByte();
                int length = reader.ReadInt32();
                byte[] payload = reader.ReadBytes(length);

                try
                {
                    handlePacket((PacketType)packetId, payload);
                }
                catch (EndOfStreamException e)
                {
                    // Each packet has already been isolated from the response stream above,
                    // so a truncated/older packet must not prevent later packets being handled.
                    Logger.Error(e, $"Stable Bancho packet {packetId} ended before its payload was fully read.");
                }
            }
        }

        private void handlePacket(PacketType type, byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                switch (type)
                {
                    case PacketType.Bancho_Ping:
                        if (!IsDisposing)
                            sendEmptyPacket(PacketType.Osu_Pong).FireAndForget();
                        break;

                    case PacketType.Bancho_LoginReply:
                        int userId = reader.ReadInt32();

                        if (HasSuccessfulLogin(userId, token))
                        {
                            localUserId = userId;
                            OnLoginSuccess?.Invoke(userId);
                        }

                        break;

                    case PacketType.Bancho_SendMessage:
                        OnMessageReceived?.Invoke(new bMessage(reader));
                        break;

                    case PacketType.Bancho_SpectatorJoined:
                        OnSpectatorJoined?.Invoke(reader.ReadInt32());
                        break;

                    case PacketType.Bancho_SpectatorLeft:
                        OnSpectatorLeft?.Invoke(reader.ReadInt32());
                        break;

                    case PacketType.Bancho_SpectateFrames:
                        var bundle = new bReplayFrameBundle(reader);
                        OnReplayFramesReceived?.Invoke(bundle);
                        break;

                    case PacketType.Bancho_SpectatorCantSpectate:
                        OnSpectatorCantSpectate?.Invoke(reader.ReadInt32());
                        break;

                    case PacketType.Bancho_MatchNew:
                        OnMatchCreated?.Invoke(new MultiplayerMatch(reader));
                        break;

                    case PacketType.Bancho_MatchUpdate:
                        OnMatchUpdated?.Invoke(new MultiplayerMatch(reader));
                        break;

                    case PacketType.Bancho_MatchComplete:
                        OnMatchComplete?.Invoke();
                        break;

                    case PacketType.Bancho_MatchDisband:
                        OnMatchDisbanded?.Invoke(reader.ReadInt32());
                        break;

                    case PacketType.Bancho_UserPresence:
                        handleUserPresence(reader);
                        break;

                    case PacketType.Bancho_UserPresenceSingle:
                    case PacketType.Bancho_UserPresenceBundle:
                    case PacketType.Bancho_HandleUserQuit:
                        break;

                    case PacketType.Bancho_FellowSpectatorJoined:
                        OnFellowSpectatorJoined?.Invoke(reader.ReadInt32());
                        break;

                    case PacketType.Bancho_FellowSpectatorLeft:
                        OnFellowSpectatorLeft?.Invoke(reader.ReadInt32());
                        break;

                    case PacketType.Bancho_HandleOsuUpdate:
                        handleUserStatus(reader);
                        break;
                }
            }
        }

        private void handleUserPresence(BinaryReader reader)
        {
            int userId = reader.ReadInt32();

            if (userId < 0)
                userId = -userId;

            string username = reader.ReadBString();

            knownUsernames[userId] = username;
        }

        private void handleUserStatus(BinaryReader reader)
        {
            int userId = reader.ReadInt32();
            byte status = reader.ReadByte();
            string statusText = reader.ReadBString();
            string beatmapChecksum = reader.ReadBString();
            LegacyMods mods = (LegacyMods)reader.ReadUInt32();
            byte playMode = reader.ReadByte();
            int beatmapId = reader.ReadInt32();

            string username = knownUsernames.TryGetValue(userId, out string? knownUsername)
                ? knownUsername
                : userId.ToString();

            OnUserStatusChanged?.Invoke(new StableUserStatus(userId, username, status, statusText, beatmapChecksum, mods, playMode, beatmapId));
        }

        public void StartSpectating(int userId)
        {
            sendPacket(PacketType.Osu_StartSpectating, userId).FireAndForget();
        }

        private async Task sendEmptyPacket(PacketType type)
        {
            if (token == null || IsDisposing || cts.IsCancellationRequested) return;

            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write((short)type);
                writer.Write((byte)0);
                writer.Write(0);

                await performRequestAsync(ms.ToArray()).ConfigureAwait(false);
            }
        }

        private async Task sendPacket(PacketType type, int value)
        {
            if (token == null || IsDisposing || cts.IsCancellationRequested) return;

            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write((short)type);
                writer.Write((byte)0);
                writer.Write(4);
                writer.Write(value);

                await performRequestAsync(ms.ToArray()).ConfigureAwait(false);
            }
        }

        private async Task sendStringPacket(PacketType type, string value)
        {
            if (token == null || IsDisposing || cts.IsCancellationRequested) return;

            await performRequestAsync(CreateStringPacket(type, value)).ConfigureAwait(false);
        }

        internal static byte[] CreateStringPacket(PacketType type, string value)
        {
            byte[] stringPayload;

            using (var payloadStream = new MemoryStream())
            using (var payloadWriter = new BinaryWriter(payloadStream, Encoding.UTF8, leaveOpen: true))
            {
                byte[] encodedValue = Encoding.UTF8.GetBytes(value);
                payloadWriter.Write((byte)0x0b);

                int remainingLength = encodedValue.Length;

                while (remainingLength >= 0x80)
                {
                    payloadWriter.Write((byte)((remainingLength & 0x7f) | 0x80));
                    remainingLength >>= 7;
                }

                payloadWriter.Write((byte)remainingLength);
                payloadWriter.Write(encodedValue);
                payloadWriter.Flush();
                stringPayload = payloadStream.ToArray();
            }

            using var packetStream = new MemoryStream();

            using (var packetWriter = new BinaryWriter(packetStream, Encoding.UTF8, leaveOpen: true))
            {
                packetWriter.Write((short)type);
                packetWriter.Write((byte)0);
                packetWriter.Write(stringPayload.Length);
                packetWriter.Write(stringPayload);
            }

            return packetStream.ToArray();
        }

        private async Task performRequestAsync(byte[] payload, bool includeTokenHeader = true, bool includeVersionHeader = false, bool updateTokenFromResponse = false)
        {
            if (IsDisposing || cts.IsCancellationRequested)
                return;

            await requestSemaphore.WaitAsync(cts.Token).ConfigureAwait(false);

            try
            {
                if (IsDisposing || cts.IsCancellationRequested)
                    return;

                var request = new OsuWebRequest(endpoint);
                request.Method = HttpMethod.Post;
                request.AllowInsecureRequests = allowInsecureEndpoint;

                if (!string.IsNullOrWhiteSpace(endpointHost))
                    request.AddHeader("Host", endpointHost);

                if (allowInsecureEndpoint)
                {
                    request.AddHeader("X-Forwarded-For", "127.0.0.1");
                    request.AddHeader("X-Real-IP", "127.0.0.1");
                }

                if (includeVersionHeader)
                    request.AddHeader("osu-version", version!);

                if (includeTokenHeader && !string.IsNullOrEmpty(token))
                    request.AddHeader("osu-token", token);

                request.AddRaw(payload);

                await request.PerformAsync(cts.Token).ConfigureAwait(false);

                if (updateTokenFromResponse && request.ResponseHeaders?.TryGetValues("cho-token", out var tokens) == true)
                    token = tokens.FirstOrDefault();

                if (request.ResponseStream == null || !request.ResponseStream.CanRead)
                    return;

                if (request.ResponseStream.CanSeek && request.ResponseStream.Length == 0)
                    return;

                using (var reader = new BinaryReader(request.ResponseStream, Encoding.UTF8, leaveOpen: false))
                {
                    parsePackets(reader);
                }
            }
            finally
            {
                requestSemaphore.Release();
            }
        }

        protected override void Dispose(bool isDisposing)
        {
            Interlocked.Exchange(ref disposeState, 1);
            token = null;
            cts.Cancel();
            base.Dispose(isDisposing);
        }

        private bool IsDisposing => Volatile.Read(ref disposeState) != 0;

        private bool IsShuttingDown([NotNullWhen(true)] Exception? exception) =>
            IsDisposing || cts.IsCancellationRequested || exception is OperationCanceledException || exception is ObjectDisposedException;
    }

    public readonly record struct StableUserStatus(
        int UserId,
        string Username,
        byte Status,
        string StatusText,
        string BeatmapChecksum,
        LegacyMods Mods,
        byte PlayMode,
        int BeatmapId);

    public enum PacketType : short
    {
        Osu_Pong = 4,
        Bancho_LoginReply = 5,
        Bancho_SendMessage = 7,
        Bancho_Ping = 8,
        Bancho_HandleOsuUpdate = 11,
        Bancho_HandleUserQuit = 12,
        Bancho_SpectatorJoined = 13,
        Bancho_SpectatorLeft = 14,
        Bancho_SpectateFrames = 15,
        Osu_StartSpectating = 16,
        Osu_StopSpectating = 17,
        Osu_CantSpectate = 21,
        Bancho_SpectatorCantSpectate = 22,
        Bancho_MatchUpdate = 26,
        Bancho_MatchNew = 27,
        Bancho_MatchDisband = 28,
        Bancho_FellowSpectatorJoined = 42,
        Bancho_FellowSpectatorLeft = 43,
        Osu_LobbyPart = 29,
        Osu_LobbyJoin = 30,
        Bancho_MatchComplete = 58,
        Osu_ChannelJoin = 63,
        Osu_ChannelLeave = 78,
        Bancho_UserPresence = 83,
        Bancho_UserPresenceSingle = 95,
        Bancho_UserPresenceBundle = 96,
        Osu_SpecialJoinMatchChannel = 108,
    }
}
