using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using TenonAdmin.Core;

namespace TenonAdmin.Observability.OpenTelemetry;

/// <summary>
/// OpenTelemetry 可观测性卫星包装配入口。订阅 <see cref="TenonDiagnostics"/> 暴露的原生
/// <c>ActivitySource</c> 与 <c>Meter</c>，并按配置接通 ASP.NET Core / HttpClient / Runtime 采集与 OTLP 导出。
/// </summary>
public static class OpenTelemetrySetup
{
    /// <summary>
    /// 按配置节 <c>TenonAdmin:Observability</c> 启用 OpenTelemetry；
    /// 当 <see cref="OpenTelemetryOptions.Enabled"/> 为 <c>false</c> 时为空操作，不影响零配置开发体验。
    /// </summary>
    public static IServiceCollection AddTenonAdminOpenTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(OpenTelemetryOptions.SectionName).Get<OpenTelemetryOptions>()
            ?? new OpenTelemetryOptions();
        if (!options.Enabled)
            return services;

        return Register(services, options, configureTracing, configureMetrics);
    }

    /// <summary>通过配置委托启用 OpenTelemetry（调用即默认启用，可在委托中覆写选项或置 Enabled=false）。</summary>
    public static IServiceCollection AddTenonAdminOpenTelemetry(
        this IServiceCollection services,
        Action<OpenTelemetryOptions> configure,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new OpenTelemetryOptions { Enabled = true };
        configure(options);
        if (!options.Enabled)
            return services;

        return Register(services, options, configureTracing, configureMetrics);
    }

    /// <summary>显式传入 <see cref="OpenTelemetryOptions"/> 启用 OpenTelemetry。</summary>
    public static IServiceCollection AddTenonAdminOpenTelemetry(
        this IServiceCollection services,
        OpenTelemetryOptions options,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        if (!options.Enabled)
            return services;

        return Register(services, options, configureTracing, configureMetrics);
    }

    private static IServiceCollection Register(
        IServiceCollection services,
        OpenTelemetryOptions options,
        Action<TracerProviderBuilder>? configureTracing,
        Action<MeterProviderBuilder>? configureMetrics)
    {
        options.Validate();
        services.TryAddSingleton(options);

        if (!options.EnableTracing && !options.EnableMetrics)
            return services;

        var otel = services.AddOpenTelemetry();

        if (options.EnableTracing)
        {
            otel.WithTracing(tracing =>
            {
                tracing
                    .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(options.TraceSamplingRatio)))
                    .AddSource(TenonDiagnostics.ActivitySourceName);

                foreach (var source in options.AdditionalSources)
                {
                    if (!string.IsNullOrWhiteSpace(source))
                        tracing.AddSource(source.Trim());
                }

                if (options.EnableAspNetCoreInstrumentation)
                {
                    tracing.AddAspNetCoreInstrumentation(asp =>
                    {
                        asp.Filter = ctx => options.ShouldTracePath(ctx.Request.Path.Value);
                    });
                }

                if (options.EnableHttpClientInstrumentation)
                {
                    tracing.AddHttpClientInstrumentation(http =>
                    {
                        http.FilterHttpRequestMessage = req =>
                            !req.Options.TryGetValue(TenonDiagnostics.SuppressHttpClientTelemetryOptionKey, out var suppress) || !suppress;
                    });
                }

                if (options.ResolveOtlpEndpoint("v1/traces") is { } traceEndpoint)
                {
                    tracing.AddOtlpExporter(otlp => ConfigureOtlp(otlp, traceEndpoint, options));
                }

                if (options.ConsoleExporter)
                    tracing.AddConsoleExporter();

                configureTracing?.Invoke(tracing);
            });

            services.ConfigureOpenTelemetryTracerProvider((sp, tracing) =>
                tracing.ConfigureResource(resource => ConfigureResourceBuilder(resource, options, sp)));
        }

        if (options.EnableMetrics)
        {
            otel.WithMetrics(metrics =>
            {
                metrics.AddMeter(TenonDiagnostics.MeterName);

                foreach (var meter in options.AdditionalMeters)
                {
                    if (!string.IsNullOrWhiteSpace(meter))
                        metrics.AddMeter(meter.Trim());
                }

                if (options.EnableAspNetCoreInstrumentation)
                    metrics.AddAspNetCoreInstrumentation();

                if (options.EnableHttpClientInstrumentation)
                    metrics.AddHttpClientInstrumentation();

                if (options.EnableRuntimeInstrumentation)
                    metrics.AddRuntimeInstrumentation();

                if (options.ResolveOtlpEndpoint("v1/metrics") is { } metricEndpoint)
                {
                    metrics.AddOtlpExporter(otlp => ConfigureOtlp(otlp, metricEndpoint, options));
                }

                if (options.ConsoleExporter)
                    metrics.AddConsoleExporter();

                configureMetrics?.Invoke(metrics);
            });

            services.ConfigureOpenTelemetryMeterProvider((sp, metrics) =>
                metrics.ConfigureResource(resource => ConfigureResourceBuilder(resource, options, sp)));
        }

        return services;
    }

    private static void ConfigureResourceBuilder(
        ResourceBuilder resource,
        OpenTelemetryOptions options,
        IServiceProvider serviceProvider)
    {
        resource.AddService(
            serviceName: options.ServiceName.Trim(),
            serviceNamespace: string.IsNullOrWhiteSpace(options.ServiceNamespace) ? null : options.ServiceNamespace.Trim(),
            serviceVersion: string.IsNullOrWhiteSpace(options.ServiceVersion) ? null : options.ServiceVersion.Trim());

        var attributes = new Dictionary<string, object>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(options.DeploymentEnvironment))
            attributes["deployment.environment"] = options.DeploymentEnvironment.Trim();

        foreach (var enricher in serviceProvider.GetServices<IOpenTelemetryResourceEnricher>())
            enricher.Enrich(attributes);

        if (attributes.Count > 0)
            resource.AddAttributes(attributes);
    }

    private static void ConfigureOtlp(
        OtlpExporterOptions otlp,
        Uri endpoint,
        OpenTelemetryOptions options)
    {
        otlp.Endpoint = endpoint;
        otlp.Protocol = options.IsHttpProtobuf()
            ? OtlpExportProtocol.HttpProtobuf
            : OtlpExportProtocol.Grpc;

        if (!string.IsNullOrWhiteSpace(options.OtlpHeaders))
            otlp.Headers = options.OtlpHeaders.Trim();
    }
}
