using System.Net;
using Microsoft.Extensions.Logging;

namespace Beskar.Cache.Server.Server;

public sealed partial class CacheServer
{
   [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Beskar.Cache server listening on {LocalAddress} ({Transport})")]
   private static partial void LogServerStarted(ILogger logger, EndPoint localAddress, string transport);

   [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Beskar.Cache server stopped on {LocalAddress}")]
   private static partial void LogServerStopped(ILogger logger, EndPoint localAddress);

   [LoggerMessage(EventId = 1003, Level = LogLevel.Warning, Message = "Rejected client {RemoteAddress} because MaxConnections ({MaxConnections}) was reached")]
   private static partial void LogConnectionLimitReached(ILogger logger, EndPoint remoteAddress, int maxConnections);

   [LoggerMessage(EventId = 1004, Level = LogLevel.Warning, Message = "Closing session {SessionId} due to protocol error: {Reason}")]
   private static partial void LogProtocolViolation(ILogger logger, Guid sessionId, string reason);

   [LoggerMessage(EventId = 1005, Level = LogLevel.Debug, Message = "Session {SessionId} disconnected with error: {Message}")]
   private static partial void LogSessionError(ILogger logger, Guid sessionId, string message);

   [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "Invalidation publisher error: {Message}")]
   private static partial void LogInvalidationError(ILogger logger, string message);
}
