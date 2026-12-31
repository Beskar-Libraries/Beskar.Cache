using System.Net;
using Microsoft.Extensions.Logging;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "Connected to Beskar.Cache server at {EndPoint} (MaxFrame={MaxFrameBytes}B)")]
   private static partial void LogConnected(ILogger logger, EndPoint endPoint, int maxFrameBytes);

   [LoggerMessage(EventId = 2002, Level = LogLevel.Warning, Message = "Disconnected from Beskar.Cache server at {EndPoint}: {Reason}")]
   private static partial void LogDisconnected(ILogger logger, EndPoint endPoint, string reason);

   [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "Failed to connect to Beskar.Cache server at {EndPoint}: {Reason}")]
   private static partial void LogConnectFailed(ILogger logger, EndPoint endPoint, string reason);
}
