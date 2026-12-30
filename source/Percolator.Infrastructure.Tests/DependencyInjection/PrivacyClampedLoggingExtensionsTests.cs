namespace Percolator.Infrastructure.Tests.DependencyInjection;

using System;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Percolator.Infrastructure.DependencyInjection;

[TestFixture]
public sealed class PrivacyClampedLoggingExtensionsTests
{
    [TestCase("Microsoft.AspNetCore")]
    [TestCase("Microsoft.AspNetCore.Hosting")]
    [TestCase("Microsoft.AspNetCore.Server.Kestrel")]
    [TestCase("Microsoft.AspNetCore.Server.Kestrel.Http2")]
    [TestCase("Grpc")]
    [TestCase("Grpc.AspNetCore.Server")]
    [TestCase("Microsoft.EntityFrameworkCore")]
    [TestCase("Microsoft.EntityFrameworkCore.Database.Command")]
    [TestCase("Percolator")]
    [TestCase("Percolator.Infrastructure")]
    [TestCase("Percolator.Infrastructure.Transport.Endpoints")]
    public void AddPrivacyClampedLogging_ClampsFrameworkCategoriesToWarning(string category)
    {
        using var factory = LoggerFactory.Create(builder =>
            builder.AddPrivacyClampedLogging().AddProvider(new EnabledLoggerProvider()));

        var logger = factory.CreateLogger(category);

        logger.IsEnabled(LogLevel.Information).Should().BeFalse();
        logger.IsEnabled(LogLevel.Warning).Should().BeTrue();
    }

    [Test]
    public void AddPrivacyClampedLogging_LeavesUnclampedCategoriesAtInformation()
    {
        using var factory = LoggerFactory.Create(builder =>
            builder.AddPrivacyClampedLogging().AddProvider(new EnabledLoggerProvider()));

        var logger = factory.CreateLogger("ThirdParty.Component");

        logger.IsEnabled(LogLevel.Information).Should().BeTrue();
    }

    private sealed class EnabledLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new EnabledLogger();

        public void Dispose() { }

        private sealed class EnabledLogger : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
            }
        }
    }
}
