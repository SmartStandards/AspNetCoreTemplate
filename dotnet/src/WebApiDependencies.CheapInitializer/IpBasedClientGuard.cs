using Logging.SmartStandards;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.ClientGuard;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace Microsoft.AspNetCore {

  /// <summary>
  /// Lightweight, settings-driven request-level protection (NOT a firewall): a client address allow list
  /// ('AllowedClients'), per-IP and overall call limits over sliding windows ('ClientPerIpCallLimit',
  /// 'ClientAlloverCallLimit'), a gentle delay stage ('ClientThrottleDelay') and optional trusted reverse proxies
  /// ('ClientForwardedHeaderTrustedProxies'). Missing settings mean 'open / unlimited'.
  /// See skill 'lightweight-http-transport-protection' for the canonical rules.
  /// </summary>
  public static class IpBasedClientGuard {

    //Log event kind ids of the IpBasedClientGuard: range 61000-61099
    internal const int EventKindGuardConfigured = 61000;
    internal const int EventKindClientNotAllowed = 61001;
    internal const int EventKindPerIpLimitReached = 61002;
    internal const int EventKindAlloverLimitReached = 61003;

    /// <summary>
    /// Parses and validates the settings (fail fast on invalid syntax), starts the periodic DNS refresh and
    /// inserts the guard as the very first middleware of the request pipeline (via an IStartupFilter).
    /// Calling this method more than once has no additional effect.
    /// </summary>
    public static void Register(IServiceCollection services, IConfiguration config) {

      if (services.Any((descriptor) => descriptor.ServiceType == typeof(ClientGuardEngine))) {
        return;
      }

      ClientGuardSettings settings = ClientGuardSettings.Parse((settingName) => config[settingName], null);

      settings.AllowedClients.StartPeriodicDnsRefresh();
      settings.TrustedProxies.StartPeriodicDnsRefresh();

      ClientGuardEngine engine = new ClientGuardEngine(settings, null);

      services.AddSingleton<ClientGuardEngine>(engine);
      services.AddSingleton<IStartupFilter>(new ClientGuardStartupFilter(engine));

      DevLogger.LogInformation(
        2091731474436362240L, EventKindGuardConfigured,
        "IpBasedClientGuard configured: {Settings}", settings.Describe()
      );

    }

    /// <summary>
    /// Evaluates one request: rejects it (403/429/503), delays it (delay stage) or passes it to the next middleware.
    /// NOTE: async is used here intentionally, because the delay stage must not block worker threads.
    /// </summary>
    internal static async Task InvokeAsync(HttpContext context, RequestDelegate next, ClientGuardEngine engine) {

      IPAddress clientAddress = engine.ResolveClientAddress(
        context.Connection.RemoteIpAddress, context.Request.Headers["X-Forwarded-For"].ToString()
      );

      ClientGuardDecision decision = engine.Evaluate(clientAddress, true);

      if (decision.Verdict == ClientGuardVerdict.Wait) {

        try {
          await Task.Delay(TimeSpan.FromTicks(decision.Ticks), context.RequestAborted);
        }
        catch (TaskCanceledException) {
          engine.EndWaiting(clientAddress);
          return;
        }

        engine.EndWaiting(clientAddress);

        decision = engine.Evaluate(clientAddress, false);
      }

      if (decision.Verdict == ClientGuardVerdict.Allowed) {
        await next.Invoke(context);
        return;
      }

      await WriteRejectionAsync(context, clientAddress, decision, engine);

    }

    /// <summary>
    /// Writes the rejection response (status, reason phrase, plain-text body, Retry-After) and logs it rate-limited.
    /// </summary>
    private static Task WriteRejectionAsync(
      HttpContext context, IPAddress clientAddress, ClientGuardDecision decision, ClientGuardEngine engine
    ) {

      int statusCode;
      string reason;
      bool sendRetryAfter = true;

      if (decision.Verdict == ClientGuardVerdict.NotAllowed) {
        statusCode = StatusCodes.Status403Forbidden;
        reason = $"Client address {clientAddress} is not allowed";
        sendRetryAfter = false;
      }
      else if (decision.Verdict == ClientGuardVerdict.PerIpLimitReached) {
        statusCode = StatusCodes.Status429TooManyRequests;
        reason = $"Rate limit reached for client {clientAddress} ({decision.Window.ToString().ToLowerInvariant()})";
      }
      else {
        statusCode = StatusCodes.Status503ServiceUnavailable;
        reason = "Service is busy - please retry later";
      }

      LogRejection(clientAddress, decision, engine, reason);

      context.Response.StatusCode = statusCode;

      IHttpResponseFeature responseFeature = context.Features.Get<IHttpResponseFeature>();

      if (responseFeature != null) {
        responseFeature.ReasonPhrase = reason;
      }

      if (sendRetryAfter) {
        context.Response.Headers["Retry-After"] = decision.RetryAfterSeconds.ToString();
      }

      context.Response.ContentType = "text/plain; charset=utf-8";

      return context.Response.WriteAsync(reason);
    }

    /// <summary>
    /// Logs a rejection at most once per minute for each client address and verdict.
    /// </summary>
    private static void LogRejection(IPAddress clientAddress, ClientGuardDecision decision, ClientGuardEngine engine, string reason) {

      if (!engine.ShouldLogRejection(clientAddress, decision.Verdict)) {
        return;
      }

      if (decision.Verdict == ClientGuardVerdict.NotAllowed) {
        DevLogger.LogWarning(2091731474436362241L, EventKindClientNotAllowed, "IpBasedClientGuard rejected request: {Reason}", reason);
      }
      else if (decision.Verdict == ClientGuardVerdict.PerIpLimitReached) {
        DevLogger.LogWarning(2091731474436362242L, EventKindPerIpLimitReached, "IpBasedClientGuard rejected request: {Reason}", reason);
      }
      else {
        DevLogger.LogWarning(
          2091731474436362243L, EventKindAlloverLimitReached,
          "IpBasedClientGuard rejected request of client {ClientAddress}: overall limit reached ({Window})",
          clientAddress.ToString(), decision.Window.ToString().ToLowerInvariant()
        );
      }

    }

  }

  namespace ClientGuard {

    /// <summary>
    /// Inserts the guard middleware in front of everything the application configures.
    /// </summary>
    internal sealed class ClientGuardStartupFilter : IStartupFilter {

      private readonly ClientGuardEngine _Engine;

      public ClientGuardStartupFilter(ClientGuardEngine engine) {

        _Engine = engine;

      }

      /// <summary>
      /// Wraps the application's pipeline configuration and prepends the guard middleware.
      /// </summary>
      public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) {

        return (app) => {

          if (!_Engine.Settings.IsInactive) {
            app.Use((context, nextMiddleware) => IpBasedClientGuard.InvokeAsync(context, nextMiddleware, _Engine));
          }

          next.Invoke(app);
        };
      }

    }

  }

}
