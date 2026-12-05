namespace ServiceLib.Tests.Handler;

public class ZapretStrategyParserTests
{
    private const string BinDir = @"C:\app\bin\zapret\current\bin";
    private const string ListsDir = @"C:\app\bin\zapret\current\lists";

    // Shortened copy of Flowseal zapret-discord-youtube 1.10.4 general.bat (MIT).
    private const string GeneralBat = """
        @echo off
        chcp 65001 > nul
        :: 65001 - UTF-8

        cd /d "%~dp0"
        call service.bat status_zapret
        call service.bat load_user_lists
        echo:

        set "BIN=%~dp0bin\"
        set "LISTS=%~dp0lists\"
        cd /d %BIN%

        start "zapret: %~n0" /min "%BIN%winws.exe" --wf-tcp=80,443,2053,%GameFilterTCP% --wf-udp=443,19294-19344,50000-50100,%GameFilterUDP% ^
        --filter-udp=443 --hostlist="%LISTS%list-general.txt" --hostlist="%LISTS%list-general-user.txt" --dpi-desync=fake --dpi-desync-fake-quic="%BIN%quic_initial_www_google_com.bin" --new ^
        --filter-tcp=80,443,8443 --ipset="%LISTS%ipset-all.txt" --ipset-exclude="%LISTS%ipset-exclude.txt" --dpi-desync=multisplit --new ^
        --filter-tcp=%GameFilterTCP% --ipset="%LISTS%ipset-all.txt" --dpi-desync=multisplit --dpi-desync-cutoff=n3
        """;

    [Test]
    public async Task Parse_GeneralBat_ExpandsPathsAndJoinsContinuationLines()
    {
        // Windows paths and winws-only behaviour (Linux and macOS use tpws).
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var args = ZapretStrategyParser.Parse(GeneralBat, BinDir, ListsDir, "disabled", out var error);

        await args.Should().NotBeNull().Because(error);
        await args![0].Should().BeEqualTo("--wf-tcp=80,443,2053,12");
        await args[1].Should().BeEqualTo("--wf-udp=443,19294-19344,50000-50100,12");
        await args.Should().Contain(@"--hostlist=C:\app\bin\zapret\current\lists\list-general-user.txt");
        await args.Should().Contain(@"--dpi-desync-fake-quic=C:\app\bin\zapret\current\bin\quic_initial_www_google_com.bin");
        await args[^1].Should().BeEqualTo("--dpi-desync-cutoff=n3");
        await args.Should().NotContain("^");
        await args.Where(a => a.Contains('%') || a.Contains('"')).Should().BeEmpty();
    }

    [Test]
    public async Task Parse_AddsClientIpsetNextToEveryIpsetAll()
    {
        // Windows paths and winws-only behaviour (Linux and macOS use tpws).
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var args = ZapretStrategyParser.Parse(GeneralBat, BinDir, ListsDir, "disabled", out _)!;

        var userIpset = $@"--ipset={ListsDir}\{ZapretStrategyParser.UserIpsetFile}";
        await args.Count(a => a == userIpset).Should().BeEqualTo(2);
        var first = args.IndexOf(@"--ipset=C:\app\bin\zapret\current\lists\ipset-all.txt");
        await args[first + 1].Should().BeEqualTo(userIpset);
    }

    [Test]
    [Arguments("disabled", "12", "12")]
    [Arguments("all", "1024-65535", "1024-65535")]
    [Arguments("tcp", "1024-65535", "12")]
    [Arguments("udp", "12", "1024-65535")]
    [Arguments(null, "12", "12")]
    public async Task Parse_GameFilterModes_FillPortRanges(string? mode, string tcp, string udp)
    {
        var args = ZapretStrategyParser.Parse(GeneralBat, BinDir, ListsDir, mode, out _)!;

        await args[0].Should().EndWith("," + tcp);
        await args[1].Should().EndWith("," + udp);
        await args.Should().Contain("--filter-tcp=" + tcp);
    }

    [Test]
    public async Task Parse_CaretEscape_IsRemovedOutsideQuotes()
    {
        const string bat = "start \"z\" /min \"%BIN%winws.exe\" --dpi-desync-fake-tls=0x00000000 --dpi-desync-fake-tls=^! \"--x=a^b\"\r\n";
        var args = ZapretStrategyParser.Parse(bat, BinDir, ListsDir, null, out var error)!;

        await args.Should().NotBeNull().Because(error);
        await args.Should().Contain("--dpi-desync-fake-tls=!");
        await args.Should().Contain("--x=a^b");
    }

    [Test]
    public async Task Parse_NoWinws_ReturnsError()
    {
        var args = ZapretStrategyParser.Parse("@echo off\r\necho hello\r\n", BinDir, ListsDir, null, out var error);

        await args.Should().BeNull();
        await error.Should().Contain("winws.exe");
    }

    [Test]
    public async Task Parse_UnknownVariable_ReturnsError()
    {
        const string bat = "\"%BIN%winws.exe\" --wf-tcp=%SomethingElse% --new";
        var args = ZapretStrategyParser.Parse(bat, BinDir, ListsDir, null, out var error);

        await args.Should().BeNull();
        await error.Should().Contain("%SomethingElse%");
    }

    [Test]
    public async Task Parse_CrLfLineEndings_Work()
    {
        var args = ZapretStrategyParser.Parse(GeneralBat.Replace("\n", "\r\n"), BinDir, ListsDir, null, out var error);

        await args.Should().NotBeNull().Because(error);
        await args![^1].Should().BeEqualTo("--dpi-desync-cutoff=n3");
    }

    [Test]
    public async Task SortStrategies_NumericAltThenFakeThenExp()
    {
        var shuffled = new[]
        {
            "general (EXP).bat", "general (ALT10).bat", "general (SIMPLE FAKE ALT).bat", "general (ALT2).bat",
            "general (FAKE TLS AUTO).bat", "general.bat", "general (FAKE TLS AUTO ALT2).bat", "general (ALT).bat",
            "general (SIMPLE FAKE).bat", "general (FAKE TLS AUTO ALT).bat", "general (ALT13).bat", "general (ALT3).bat",
        };

        var sorted = ZapretStrategyParser.SortStrategies(shuffled);

        await sorted.Should().BeEquivalentTo(new List<string>
        {
            "general.bat", "general (ALT).bat", "general (ALT2).bat", "general (ALT3).bat", "general (ALT10).bat",
            "general (ALT13).bat", "general (FAKE TLS AUTO).bat", "general (FAKE TLS AUTO ALT).bat",
            "general (FAKE TLS AUTO ALT2).bat", "general (SIMPLE FAKE).bat", "general (SIMPLE FAKE ALT).bat",
            "general (EXP).bat",
        });
        await string.Join("|", sorted).Should().BeEqualTo(string.Join("|", new[]
        {
            "general.bat", "general (ALT).bat", "general (ALT2).bat", "general (ALT3).bat", "general (ALT10).bat",
            "general (ALT13).bat", "general (FAKE TLS AUTO).bat", "general (FAKE TLS AUTO ALT).bat",
            "general (FAKE TLS AUTO ALT2).bat", "general (SIMPLE FAKE).bat", "general (SIMPLE FAKE ALT).bat",
            "general (EXP).bat",
        }));
    }

    [Test]
    public async Task ListStrategies_DefaultFirstAndIgnoresServiceBat()
    {
        var dir = Path.Combine(Path.GetTempPath(), "zapret-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var n in new[] { "service.bat", "general (ALT2).bat", "general.bat", "general (ALT).bat" })
            {
                File.WriteAllText(Path.Combine(dir, n), "");
            }

            var list = ZapretStrategyParser.ListStrategies(dir);

            await list.Should().HaveCount(3);
            await list[0].Should().BeEqualTo("general.bat");
            await list.Should().NotContain("service.bat");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private const string Zapret2GeneralBat = """
        @echo off
        set "BIN=%~dp0bin\"
        set "LISTS=%~dp0lists\"
        set "LUA=%~dp0lua\"
        start "zapret: %~n0" /min "%BIN%winws2.exe" --wf-tcp-out=80,443,%GameFilterTCP% --wf-udp-out=443,%GameFilterUDP% %YoutubeWSOptions% ^

        --lua-init=@"%LUA%blobs.lua" ^
        --lua-init=@"%LUA%zapret-lib.lua" ^
        --lua-init=@"%LUA%zapret-antidpi.lua" ^

        --template=i ^
        --ipset-exclude="%LISTS%ipset-exclude.txt" ^
        --new ^

        %YoutubeWSProfile% ^
        --name="Domain TLS" ^
        --filter-tcp=80,443 ^
        --hostlist="%LISTS%list-general.txt" ^
        --payload=tls_client_hello,http_req ^
        --lua-desync=multisplit:pos=1:seqovl=568:seqovl_pattern=tls_4pda ^
        --new ^

        --name="IP TLS" ^
        --filter-tcp=80,443 ^
        --ipset="%LISTS%ipset-all.txt" ^
        --payload=tls_client_hello ^
        --lua-desync=multisplit:pos=1:seqovl=568:seqovl_pattern=tls_4pda
        """;

    [Test]
    public async Task Parse_Zapret2_HandlesBlankLinesLuaVarsAndYoutubeWs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var luaDir = @"C:\z\lua";
        var args = ZapretStrategyParser.Parse(
            Zapret2GeneralBat,
            BinDir,
            ListsDir,
            "disabled",
            ZapretStrategyParser.YoutubeWsDefault,
            luaDir,
            out var isZapret2,
            out var error);

        await error.Should().BeEmpty();
        await isZapret2.Should().BeTrue();
        await args.Should().NotBeNull();
        await args!.Should().Contain("--wf-tcp-out=80,443,12");
        await args!.Should().Contain("--wf-tcp-empty=1");
        await args!.Should().Contain(@"--lua-init=@C:\z\lua\blobs.lua");
        await args!.Should().Contain(@"--lua-init=@C:\z\lua\wssize-compensate.lua");
        await args!.Should().Contain("--name=GooglevideoWS");
        await args!.Should().Contain("--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero");
        await args!.Should().Contain($@"--ipset={ListsDir}\{ZapretStrategyParser.UserIpsetFile}");
    }

    [Test]
    public async Task Parse_Zapret2_YoutubeWsDisabledAndFakeModes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var luaDir = @"C:\z\lua";

        var off = ZapretStrategyParser.Parse(Zapret2GeneralBat, BinDir, ListsDir, "disabled", "disabled", luaDir, out var isV2Off, out var errOff);
        await errOff.Should().BeEmpty();
        await isV2Off.Should().BeTrue();
        await off!.Should().NotContain("--name=GooglevideoWS");
        await off!.Should().NotContain("--wf-tcp-empty=1");

        var fake = ZapretStrategyParser.Parse(Zapret2GeneralBat, BinDir, ListsDir, "disabled", "ws-fake", luaDir, out _, out var errFake);
        await errFake.Should().BeEmpty();
        await fake!.Should().Contain("--blob=gz:0x00000000");
        await fake!.Should().Contain("--name=GooglevideoWS");
    }

    [Test]
    public async Task InsertVpnSection_Zapret2_MergesWfTcpOutAndKeepsTemplatesBeforeVpnProfile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var args = ZapretStrategyParser.Parse(Zapret2GeneralBat, BinDir, ListsDir, "disabled", "disabled", @"C:\z\lua", out _, out _)!;
        var vpnSection = new List<string>
        {
            "--name=DetourVPN",
            "--filter-tcp=8443",
            @"--ipset=C:\z\lists\ipset-vpn-server.txt",
            "--payload=tls_client_hello",
            "--lua-desync=fake:blob=fake_default_tls:tcp_seq=-10000:tcp_ack=-66000:repeats=6",
            "--new",
        };

        ZapretManager.InsertVpnSection(args, vpnSection, 8443, isZapret2: true);

        await args.Should().Contain("--wf-tcp-out=80,443,12,8443");
        var templateIdx = args.IndexOf("--template=i");
        var vpnIdx = args.IndexOf("--name=DetourVPN");
        var domainIdx = args.IndexOf("--name=Domain TLS");
        await (vpnIdx > templateIdx).Should().BeTrue();
        await (vpnIdx < domainIdx).Should().BeTrue();
    }

    [Test]
    public async Task ZapretDesync_RejectsV1OverlayOnZapret2Args()
    {
        var v2Args = new List<string>
        {
            "--wf-tcp-out=80,443",
            "--lua-init=@lua/zapret-lib.lua",
            "--filter-tcp=443",
            @"--hostlist=C:\z\lists\list-general.txt",
            "--payload=tls_client_hello",
            "--lua-desync=multisplit:pos=1",
        };
        await ZapretDesync.IsZapret2(v2Args).Should().BeTrue();
        await ZapretDesync.Apply(v2Args, ["--dpi-desync=fake", "--dpi-desync-fooling=badseq"], BinDir).Should().BeNull();
    }

    [Test]
    public async Task SafeWinws2Args_AllowsLuaDesyncAndDropsInjection()
    {
        var safe = VpnStrategyManager.SafeWinws2Args("--payload=tls_client_hello --lua-desync=fake:blob=fake_default_tls:repeats=6 --lua-init=@evil.lua");
        await safe.Should().HaveCount(2);
        await safe[0].Should().BeEqualTo("--payload=tls_client_hello");
        await safe[1].Should().BeEqualTo("--lua-desync=fake:blob=fake_default_tls:repeats=6");
    }
}
