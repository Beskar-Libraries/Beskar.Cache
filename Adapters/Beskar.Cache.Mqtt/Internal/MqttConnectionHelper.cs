using System.Globalization;
using System.Net;
using Beskar.Cache.Mqtt.Options;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Networking.Transports.Tcp;

namespace Beskar.Cache.Mqtt.Internal;

internal static class MqttConnectionHelper
{
   public static IMqttClient CreateClient(MqttCacheInvalidationOptions options)
   {
      if (options.ClientFactory is not null)
      {
         return options.ClientFactory();
      }

      var tcpOptions = options.TcpOptions ?? new TcpTransportOptions
      {
         NoDelay = true,
         UseSsl = options.UseTls
      };

      return MqttClientFactory.CreateTcp(tcpOptions);
   }

   public static EndPoint ResolveEndPoint(MqttCacheInvalidationOptions options)
   {
      if (options.EndPoint is not null)
      {
         return options.EndPoint;
      }

      return IPAddress.TryParse(options.Host, out var ip)
         ? new IPEndPoint(ip, options.Port)
         : new DnsEndPoint(options.Host, options.Port);
   }

   public static ConnectOptions BuildConnectOptions(MqttCacheInvalidationOptions options, string rolePrefix)
   {
      var endPoint = ResolveEndPoint(options);
      var clientId = !string.IsNullOrWhiteSpace(options.ClientId)
         ? options.ClientId
         : string.Create(CultureInfo.InvariantCulture, $"beskar-cache-{rolePrefix}-{Guid.CreateVersion7():N}");

      var builder = ConnectOptions.Create(endPoint)
         .WithProtocolVersion(MqttProtocolVersion.V50)
         .WithCleanSession(true)
         .WithKeepAlivePeriod((ushort)options.KeepAliveSeconds)
         .WithTimeout(options.ConnectTimeout)
         .WithClientId(clientId);

      if (!string.IsNullOrEmpty(options.Username))
      {
         builder.WithUsername(options.Username);
      }

      if (!string.IsNullOrEmpty(options.Password))
      {
         builder.WithPassword(options.Password);
      }

      return builder.Build();
   }

   public static bool IsSubscribeGranted(SubscribeReasonCode code)
   {
      return code is SubscribeReasonCode.GrantedQos0
         or SubscribeReasonCode.GrantedQos1
         or SubscribeReasonCode.GrantedQos2;
   }

   public static TimeSpan ComputeBackoffDelay(MqttCacheInvalidationOptions options, int attempt)
   {
      var clampedAttempt = Math.Clamp(attempt, 0, 16);
      var baseTicks = options.ReconnectBaseDelay.Ticks;
      var maxTicks = options.ReconnectMaxDelay.Ticks;

      long delayTicks;
      if (clampedAttempt == 0)
      {
         delayTicks = baseTicks;
      }
      else
      {
         var shift = 1L << clampedAttempt;
         delayTicks = baseTicks > maxTicks / shift ? maxTicks : baseTicks * shift;
      }

      return TimeSpan.FromTicks(Math.Clamp(delayTicks, baseTicks, maxTicks));
   }
}
