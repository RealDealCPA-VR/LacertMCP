using System;
using System.IO;
using System.Text.Json;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Web
{
    /// <summary>
    /// Round 7 — the v0.2.16 run saw the server restart on its own at 12:02 with
    /// nothing in the activity log. The server now records how each run ended, and
    /// a program that stops it on purpose leaves a note first.
    /// </summary>
    public sealed class ServerRunRecordTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "lacerte-runrec-" + Guid.NewGuid().ToString("N"));
        private static readonly DateTime T0 = new DateTime(2026, 12, 10, 16, 0, 0, DateTimeKind.Utc);

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }

        [Fact]
        public void FirstRun_NothingToSay_AndTheRunFileIsWritten()
        {
            var run = new ServerRunRecord(_dir);
            Assert.Null(run.Begin(100, "0.2.17", T0));
            Assert.True(File.Exists(run.RunPath));
        }

        [Fact]
        public void APreviousRunThatNeverRecordedItsEnd_IsReported_WithWhenItWasLastSeen()
        {
            var first = new ServerRunRecord(_dir);
            first.Begin(100, "0.2.16", T0);
            first.Alive(T0.AddSeconds(10)); // too soon: not written
            first.Alive(T0.AddMinutes(5));

            var next = new ServerRunRecord(_dir).Begin(200, "0.2.16", T0.AddMinutes(6));
            Assert.NotNull(next);
            Assert.Equal("The server had stopped without recording why", next!.Value.Title);
            Assert.Contains("pid 100", next.Value.Detail);
            Assert.Contains("version 0.2.16", next.Value.Detail);
            Assert.Contains(T0.AddMinutes(5).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), next.Value.Detail);
            Assert.Contains("Task Manager", next.Value.Detail);
        }

        [Fact]
        public void AStopNote_NamesWhoStoppedIt_AndIsUsedOnce()
        {
            new ServerRunRecord(_dir).Begin(100, "0.2.16", T0);
            ServerRunRecord.NoteStopRequest("lacerte-mcp update (installing a new version)", _dir, T0.AddMinutes(3));
            var run = new ServerRunRecord(_dir);
            var msg = run.Begin(200, "0.2.17", T0.AddMinutes(4));
            Assert.Equal("The server had been stopped by lacerte-mcp update (installing a new version)", msg!.Value.Title);
            Assert.False(File.Exists(run.StopNotePath));
        }

        [Fact]
        public void AStopNoteFromBeforeThatRunStarted_IsIgnored()
        {
            ServerRunRecord.NoteStopRequest("an older stop", _dir, T0.AddHours(-2));
            new ServerRunRecord(_dir).Begin(100, "0.2.16", T0);
            // That Begin consumed the old note; write another old one.
            ServerRunRecord.NoteStopRequest("an older stop", _dir, T0.AddHours(-2));
            var msg = new ServerRunRecord(_dir).Begin(200, "0.2.16", T0.AddMinutes(4));
            Assert.Equal("The server had stopped without recording why", msg!.Value.Title);
        }

        [Fact]
        public void AnEndAlreadyLogged_IsNotRepeated_OneNotLoggedIs()
        {
            var run = new ServerRunRecord(_dir);
            run.Begin(100, "0.2.17", T0);
            Assert.True(run.End("Windows is shutting down or restarting", T0.AddMinutes(1)));
            Assert.False(run.End("the process is exiting", T0.AddMinutes(1)));
            Assert.Null(new ServerRunRecord(_dir).Begin(200, "0.2.17", T0.AddMinutes(3)));

            var crashed = new ServerRunRecord(_dir);
            crashed.Begin(300, "0.2.17", T0.AddMinutes(4));
            crashed.End("stopped by an error (see startup-error.txt)", T0.AddMinutes(5), logged: false);
            var msg = new ServerRunRecord(_dir).Begin(400, "0.2.17", T0.AddMinutes(6));
            Assert.Equal("The server had stopped: stopped by an error (see startup-error.txt)", msg!.Value.Title);
        }

        [Fact]
        public void TheRunFile_SaysHowItEnded()
        {
            var run = new ServerRunRecord(_dir);
            run.Begin(100, "0.2.17", T0);
            run.End("crashed: IOException: disk full", T0.AddMinutes(2));
            using var doc = JsonDocument.Parse(File.ReadAllText(run.RunPath));
            Assert.Equal(100, doc.RootElement.GetProperty("pid").GetInt32());
            Assert.Equal("crashed: IOException: disk full", doc.RootElement.GetProperty("endReason").GetString());
            Assert.True(doc.RootElement.GetProperty("endLogged").GetBoolean());
        }

        [Fact]
        public void AnInstallerNote_WithASevenDigitFraction_IsRead()
        {
            new ServerRunRecord(_dir).Begin(100, "0.2.16", T0);
            File.WriteAllText(Path.Combine(_dir, ServerRunRecord.StopNoteFileName),
                "{\"reason\":\"install-http.ps1 (installing or reinstalling the server)\",\"atUtc\":\"2026-12-10T16:03:00.1234567Z\",\"by\":\"install-http.ps1 (pid 9)\"}");
            var msg = new ServerRunRecord(_dir).Begin(200, "0.2.17", T0.AddMinutes(4));
            Assert.Equal("The server had been stopped by install-http.ps1 (installing or reinstalling the server)", msg!.Value.Title);
            Assert.Contains("by install-http.ps1 (pid 9)", msg.Value.Detail);
        }
    }
}
