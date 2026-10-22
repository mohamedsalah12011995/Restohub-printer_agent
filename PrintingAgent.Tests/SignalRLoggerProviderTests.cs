using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class SignalRLoggerProviderTests
    {
        [Fact]
        public void WarningAndErrorMessagesAreForwardedToTheSink()
        {
            var messages = new List<string>();
            using var provider = new SignalRLoggerProvider(
                (level, category, message) =>
                    messages.Add($"{level}|{category}|{message}"));

            var logger = provider.CreateLogger("PrintingAgent.SignalR");

            logger.LogWarning("binding failure");
            logger.LogError(new InvalidOperationException("transport failed"), "connection failed");

            Assert.Contains(
                messages,
                value => value.Contains("Warning") &&
                         value.Contains("binding failure"));
            Assert.Contains(
                messages,
                value => value.Contains("Error") &&
                         value.Contains("connection failed"));
        }

        [Fact]
        public void InformationMessagesAreNotForwarded()
        {
            var messages = new List<string>();
            using var provider = new SignalRLoggerProvider(
                (level, category, message) => messages.Add(message));

            var logger = provider.CreateLogger("PrintingAgent.SignalR");
            logger.LogInformation("routine message");

            Assert.Empty(messages);
        }
    }
}
