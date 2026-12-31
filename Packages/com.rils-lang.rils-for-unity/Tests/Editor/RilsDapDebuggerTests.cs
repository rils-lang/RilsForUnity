#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Rils.CSharp;
using Rils.Unity;

namespace RilsForUnity.Tests
{
    public sealed class RilsDapDebuggerTests
    {
        private static void SendDap(NetworkStream stream, int seq, string command, string argumentsJson = "{}")
        {
            string json = $"{{\"seq\":{seq},\"type\":\"request\",\"command\":\"{command}\",\"arguments\":{argumentsJson}}}";
            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
            stream.Write(header, 0, header.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private static string ReadDap(NetworkStream stream)
        {
            int contentLength = -1;
            var lineBuf = new List<byte>(64);
            while (true)
            {
                lineBuf.Clear();
                while (true)
                {
                    int b = stream.ReadByte();
                    if (b < 0) throw new EndOfStreamException("DAP stream closed prematurely.");
                    if (b == '\n') break;
                    if (b != '\r') lineBuf.Add((byte)b);
                }
                if (lineBuf.Count == 0)
                {
                    if (contentLength >= 0) break;
                    continue;
                }
                string line = Encoding.ASCII.GetString(lineBuf.ToArray());
                int colon = line.IndexOf(':');
                if (colon > 0 && string.Equals(line.Substring(0, colon).Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    contentLength = int.Parse(line.Substring(colon + 1).Trim());
                }
            }

            byte[] buf = new byte[contentLength];
            int read = 0;
            while (read < contentLength)
            {
                int n = stream.Read(buf, read, contentLength - read);
                if (n <= 0) throw new EndOfStreamException("DAP body truncated.");
                read += n;
            }
            return Encoding.UTF8.GetString(buf);
        }

        private static string ReadUntil(NetworkStream stream, Func<string, bool> predicate, int maxMessages = 16)
        {
            for (int i = 0; i < maxMessages; i++)
            {
                string msg = ReadDap(stream);
                if (predicate(msg)) return msg;
            }
            throw new TimeoutException("Expected DAP message was not received.");
        }

        [Test]
        public void DapTcpSession_BreakpointStackVariablesExpandEvaluateSteppingAndContinue()
        {
            string source =
                "struct Hero { hp: i32 }\n" +
                "fn boost(hero: &mut Hero, bonus: i32) -> i32 {\n" +
                "    let items = vec![10, 20, 30];\n" +
                "    hero.hp += bonus;\n" +
                "    hero.hp + items[0]\n" +
                "}\n" +
                "pub fn run() -> i32 {\n" +
                "    let mut h = Hero { hp: 50 };\n" +
                "    boost(&mut h, 25)\n" +
                "}\n";

            using var rt = new RilsRuntime();
            rt.AllowStandardLibrary();
            rt.SetPassOptions(new RilsPassOptions(enableInline: false));

            // Round-trip through .rilsbc bytes to verify SECTION_DEBUG_INFO serialization end-to-end.
            byte[] bytecode;
            using (RilsModule compiled = rt.Compile(source, "Assets/RilsCrates/demo/hero.rils"))
            {
                bytecode = compiled.GetBytecode();
            }
            using RilsModule loaded = rt.LoadBytecode(bytecode);
            using RilsInstance inst = loaded.CreateInstance();

            using var dapServer = new RilsDapServer(rt.Debugger, IPAddress.Loopback, port: 0);
            dapServer.Start();
            Assert.IsTrue(dapServer.IsListening);
            Assert.Greater(dapServer.ListeningPort, 0);

            using var readyToRun = new ManualResetEventSlim(false);
            string? capturedStack = null;
            string? capturedVars = null;
            string? capturedHeroFields = null;
            string? capturedEvalBefore = null;
            string? capturedEvalVec = null;
            string? capturedEvalLen = null;
            string? capturedEvalAfterStep = null;

            Task clientTask = Task.Run(() =>
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, dapServer.ListeningPort);
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                using NetworkStream stream = client.GetStream();

                int seq = 1;
                SendDap(stream, seq++, "initialize", "{\"adapterID\":\"rils\"}");
                string initResp = ReadUntil(stream, m => m.Contains("\"command\":\"initialize\""));
                Assert.IsTrue(initResp.Contains("\"success\":true"), initResp);
                ReadUntil(stream, m => m.Contains("\"event\":\"initialized\""));

                SendDap(stream, seq++, "attach", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"attach\""));

                // Set breakpoint on line 4 (`hero.hp += bonus;`) using a full host-style path
                SendDap(stream, seq++, "setBreakpoints",
                    "{\"source\":{\"path\":\"C:/dev/MyUnityProject/Assets/RilsCrates/demo/hero.rils\"},\"breakpoints\":[{\"line\":4}]}");
                string bpResp = ReadUntil(stream, m => m.Contains("\"command\":\"setBreakpoints\""));
                Assert.IsTrue(bpResp.Contains("\"verified\":true"), bpResp);

                SendDap(stream, seq++, "configurationDone", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"configurationDone\""));

                readyToRun.Set();

                // Wait for breakpoint hit
                string stopped1 = ReadUntil(stream, m => m.Contains("\"event\":\"stopped\""));
                Assert.IsTrue(stopped1.Contains("\"reason\":\"breakpoint\""), stopped1);

                SendDap(stream, seq++, "threads", "{}");
                string threadsResp = ReadUntil(stream, m => m.Contains("\"command\":\"threads\""));
                Assert.IsTrue(threadsResp.Contains("\"id\":1"), threadsResp);

                SendDap(stream, seq++, "stackTrace", "{\"threadId\":1}");
                capturedStack = ReadUntil(stream, m => m.Contains("\"command\":\"stackTrace\""));

                SendDap(stream, seq++, "scopes", "{\"frameId\":0}");
                string scopesResp = ReadUntil(stream, m => m.Contains("\"command\":\"scopes\""));
                Match scopeRefMatch = Regex.Match(scopesResp, "\"variablesReference\":(\\d+)");
                Assert.IsTrue(scopeRefMatch.Success, scopesResp);
                int scopeRef = int.Parse(scopeRefMatch.Groups[1].Value);

                SendDap(stream, seq++, "variables", $"{{\"variablesReference\":{scopeRef}}}");
                capturedVars = ReadUntil(stream, m => m.Contains("\"command\":\"variables\""));

                // Extract hero's variablesReference and expand it
                Match heroRefMatch = Regex.Match(capturedVars, "\"name\":\"hero\".*?\"variablesReference\":(\\d+)");
                Assert.IsTrue(heroRefMatch.Success, capturedVars);
                int heroRef = int.Parse(heroRefMatch.Groups[1].Value);
                Assert.Greater(heroRef, 0);

                SendDap(stream, seq++, "variables", $"{{\"variablesReference\":{heroRef}}}");
                capturedHeroFields = ReadUntil(stream, m => m.Contains("\"command\":\"variables\""));

                // Watch/hover evaluation
                SendDap(stream, seq++, "evaluate", "{\"expression\":\"hero.hp\",\"frameId\":0}");
                capturedEvalBefore = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));

                SendDap(stream, seq++, "evaluate", "{\"expression\":\"items[1]\",\"frameId\":0}");
                capturedEvalVec = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));

                SendDap(stream, seq++, "evaluate", "{\"expression\":\"items.len()\",\"frameId\":0}");
                capturedEvalLen = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));

                // Step over line 4 -> line 5
                SendDap(stream, seq++, "next", "{\"threadId\":1}");
                ReadUntil(stream, m => m.Contains("\"command\":\"next\""));

                string stopped2 = ReadUntil(stream, m => m.Contains("\"event\":\"stopped\""));
                Assert.IsTrue(stopped2.Contains("\"reason\":\"step\""), stopped2);

                SendDap(stream, seq++, "evaluate", "{\"expression\":\"hero.hp\",\"frameId\":0}");
                capturedEvalAfterStep = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));

                // Continue to completion
                SendDap(stream, seq++, "continue", "{\"threadId\":1}");
                ReadUntil(stream, m => m.Contains("\"command\":\"continue\""));

                SendDap(stream, seq++, "disconnect", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"disconnect\""));
            });

            Assert.IsTrue(readyToRun.Wait(5000), "DAP client did not finish handshake in time.");

            RilsValue result = inst.Call("run");
            Assert.IsTrue(clientTask.Wait(10000), "DAP client task did not complete in time.");
            if (clientTask.IsFaulted) throw clientTask.Exception!;

            Assert.AreEqual(85, result.AsI32());
            StringAssert.Contains("\"name\":\"boost\"", capturedStack);
            StringAssert.Contains("\"line\":4", capturedStack);
            StringAssert.Contains("\"name\":\"bonus\"", capturedVars);
            StringAssert.Contains("\"name\":\"hp\"", capturedHeroFields);
            StringAssert.Contains("\"value\":\"50\"", capturedHeroFields);
            StringAssert.Contains("\"result\":\"50\"", capturedEvalBefore);
            StringAssert.Contains("\"result\":\"20\"", capturedEvalVec);
            StringAssert.Contains("\"result\":\"3\"", capturedEvalLen);
            StringAssert.Contains("\"result\":\"75\"", capturedEvalAfterStep);
        }

        [Test]
        public void DapTcpSession_BreakOnExceptionPausesBeforeUnwind()
        {
            string source =
                "fn boom(d: i32) -> i32 {\n" +
                "    100 / d\n" +
                "}\n" +
                "pub fn run() -> i32 {\n" +
                "    boom(0)\n" +
                "}\n";

            using var rt = new RilsRuntime();
            rt.AllowStandardLibrary();
            rt.SetPassOptions(new RilsPassOptions(enableInline: false));
            using RilsModule mod = rt.Compile(source, "exc_test.rils");
            using RilsInstance inst = mod.CreateInstance();

            using var dapServer = new RilsDapServer(rt.Debugger, IPAddress.Loopback, port: 0);
            dapServer.Start();

            using var readyToRun = new ManualResetEventSlim(false);
            string? excEvent = null;
            string? evalD = null;

            Task clientTask = Task.Run(() =>
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, dapServer.ListeningPort);
                client.ReceiveTimeout = 10000;
                using NetworkStream stream = client.GetStream();

                int seq = 1;
                SendDap(stream, seq++, "initialize", "{\"adapterID\":\"rils\"}");
                ReadUntil(stream, m => m.Contains("\"command\":\"initialize\""));
                ReadUntil(stream, m => m.Contains("\"event\":\"initialized\""));

                SendDap(stream, seq++, "attach", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"attach\""));

                SendDap(stream, seq++, "setExceptionBreakpoints", "{\"filters\":[\"all\"]}");
                ReadUntil(stream, m => m.Contains("\"command\":\"setExceptionBreakpoints\""));

                SendDap(stream, seq++, "configurationDone", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"configurationDone\""));
                readyToRun.Set();

                excEvent = ReadUntil(stream, m => m.Contains("\"event\":\"stopped\""));
                SendDap(stream, seq++, "evaluate", "{\"expression\":\"d\",\"frameId\":0}");
                evalD = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));

                SendDap(stream, seq++, "continue", "{\"threadId\":1}");
                ReadUntil(stream, m => m.Contains("\"command\":\"continue\""));

                SendDap(stream, seq++, "disconnect", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"disconnect\""));
            });

            Assert.IsTrue(readyToRun.Wait(5000));
            RilsException? thrown = Assert.Throws<RilsException>(() => inst.Call("run"));
            Assert.IsTrue(clientTask.Wait(10000));
            if (clientTask.IsFaulted) throw clientTask.Exception!;

            Assert.IsNotNull(thrown);
            StringAssert.Contains("\"reason\":\"exception\"", excEvent);
            StringAssert.Contains("\"result\":\"0\"", evalD);
        }

        [Test]
        public void DapTcpSession_RebindControllerKeepsClientConnectedAndReplaysBreakpoints()
        {
            string sourceV1 =
                "pub fn compute(x: i32) -> i32 {\n" +
                "    let mut y = x + 1;\n" +
                "    y += 0;\n" +
                "    y\n" +
                "}\n";

            string sourceV2 =
                "pub fn compute(x: i32) -> i32 {\n" +
                "    let mut y = x + 100;\n" +
                "    y += 0;\n" +
                "    y\n" +
                "}\n";

            using var rt1 = new RilsRuntime();
            rt1.AllowStandardLibrary();
            rt1.SetPassOptions(new RilsPassOptions(enableInline: false));
            using RilsModule mod1 = rt1.Compile(sourceV1, "Assets/RilsCrates/hr/calc.rils");
            using RilsInstance inst1 = mod1.CreateInstance();

            using var rt2 = new RilsRuntime();
            rt2.AllowStandardLibrary();
            rt2.SetPassOptions(new RilsPassOptions(enableInline: false));
            using RilsModule mod2 = rt2.Compile(sourceV2, "Assets/RilsCrates/hr/calc.rils");
            using RilsInstance inst2 = mod2.CreateInstance();

            using var dapServer = new RilsDapServer(rt1.Debugger, IPAddress.Loopback, port: 0);
            dapServer.Start();

            using var readyForV1 = new ManualResetEventSlim(false);
            using var v1Resumed = new ManualResetEventSlim(false);
            using var readyForV2 = new ManualResetEventSlim(false);
            string? evalV1 = null;
            string? evalV2 = null;

            Task clientTask = Task.Run(() =>
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, dapServer.ListeningPort);
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                using NetworkStream stream = client.GetStream();

                int seq = 1;
                SendDap(stream, seq++, "initialize", "{\"adapterID\":\"rils\"}");
                ReadUntil(stream, m => m.Contains("\"command\":\"initialize\""));
                ReadUntil(stream, m => m.Contains("\"event\":\"initialized\""));

                SendDap(stream, seq++, "attach", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"attach\""));

                // Set breakpoint on line 3 (`y`) once before hot-reload
                SendDap(stream, seq++, "setBreakpoints",
                    "{\"source\":{\"path\":\"C:/proj/Assets/RilsCrates/hr/calc.rils\"},\"breakpoints\":[{\"line\":3}]}");
                ReadUntil(stream, m => m.Contains("\"command\":\"setBreakpoints\""));

                SendDap(stream, seq++, "configurationDone", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"configurationDone\""));
                readyForV1.Set();

                // 1. Hit breakpoint on v1 VM
                string stop1 = ReadUntil(stream, m => m.Contains("\"event\":\"stopped\""));
                Assert.IsTrue(stop1.Contains("\"reason\":\"breakpoint\""), stop1);
                SendDap(stream, seq++, "evaluate", "{\"expression\":\"y\",\"frameId\":0}");
                evalV1 = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));
                SendDap(stream, seq++, "continue", "{\"threadId\":1}");
                ReadUntil(stream, m => m.Contains("\"command\":\"continue\""));
                v1Resumed.Set();

                // Wait for main thread to rebind DAP server to rt2 (simulating HotReloadInPlace)
                Assert.IsTrue(readyForV2.Wait(5000));

                // 2. WITHOUT reconnecting or re-sending setBreakpoints, hit the same breakpoint on v2 VM!
                string stop2 = ReadUntil(stream, m => m.Contains("\"event\":\"stopped\""));
                Assert.IsTrue(stop2.Contains("\"reason\":\"breakpoint\""), stop2);
                SendDap(stream, seq++, "evaluate", "{\"expression\":\"y\",\"frameId\":0}");
                evalV2 = ReadUntil(stream, m => m.Contains("\"command\":\"evaluate\""));
                SendDap(stream, seq++, "continue", "{\"threadId\":1}");
                ReadUntil(stream, m => m.Contains("\"command\":\"continue\""));

                SendDap(stream, seq++, "disconnect", "{}");
                ReadUntil(stream, m => m.Contains("\"command\":\"disconnect\""));
            });

            Assert.IsTrue(readyForV1.Wait(5000));
            RilsValue r1 = inst1.Call("compute", new[] { RilsValue.From(5) });
            Assert.AreEqual(6, r1.AsI32());
            Assert.IsTrue(v1Resumed.Wait(5000));

            // Rebind onto rt2 while client remains connected!
            Assert.IsTrue(dapServer.IsClientConnected);
            dapServer.RebindController(rt2.Debugger);
            Assert.IsTrue(dapServer.IsClientConnected);
            readyForV2.Set();

            RilsValue r2 = inst2.Call("compute", new[] { RilsValue.From(5) });
            Assert.AreEqual(105, r2.AsI32());

            Assert.IsTrue(clientTask.Wait(10000));
            if (clientTask.IsFaulted) throw clientTask.Exception!;

            StringAssert.Contains("\"result\":\"6\"", evalV1);
            StringAssert.Contains("\"result\":\"105\"", evalV2);
        }
    }
}
