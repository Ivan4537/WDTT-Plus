package com.wdtt.plus.ui

import java.io.File
import java.nio.file.Files
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerUninstallSafetyTest {
    private fun asset(name: String) = sequenceOf(File("src/main/assets/$name"), File("app/src/main/assets/$name")).first(File::isFile).readText()

    private class Fixture : AutoCloseable {
        val root = Files.createTempDirectory("wdtt-uninstall-").toFile()
        fun file(path: String) = File(root, path.trimStart('/'))
        fun write(path: String, value: String) = file(path).apply { parentFile.mkdirs(); writeText(value) }
        val config = file("etc/wdtt")
        init {
            for (dir in listOf("run/lock", "var/tmp", "var/lib", "var/log", "proc", "sys/class/net", "run/wdtt", "bin")) file(dir).mkdirs()
            config.mkdirs(); config.setReadable(false, false); config.setWritable(false, false); config.setExecutable(false, false)
            config.setReadable(true, true); config.setWritable(true, true); config.setExecutable(true, true)
            write("etc/wdtt/passwords.json", "synthetic-database").apply { setReadable(false, false); setWritable(false, false); setReadable(true, true); setWritable(true, true) }
            write("etc/wdtt/wg-keys.dat", "synthetic-key").apply { setReadable(false, false); setWritable(false, false); setReadable(true, true); setWritable(true, true) }
            write("etc/wdtt/operator.conf", "preserve-me")
            write("usr/local/bin/wdtt-server", "#!/bin/sh\necho 20\n").setExecutable(true)
            write("etc/systemd/system/wdtt.service", """
                # Managed by WDTT Plus Android deploy
                # WDTT deploy compatibility: 1
                [Service]
                ExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:62000 -wg-port 62001 -config-dir /etc/wdtt
            """.trimIndent() + "\n")
            write("var/log/wdtt-install.log", "synthetic-log")
            write("active", "1")
            write("rules.json", """[
              {"tag":"FOREIGN_CONTROL","port":59999}
            ]""")
            val mock = write("bin/dispatch", """
                #!/usr/bin/python3
                import json,os,sys
                from pathlib import Path
                root=Path(os.environ['WDTT_FIXTURE_ROOT'])
                name=Path(sys.argv[0]).name
                args=sys.argv[1:]
                with (root/'events').open('a') as f: f.write(name+' '+repr(args)+'\n')
                if name=='findmnt':
                    if (root/'mount-conflict').exists(): print(root/'etc/wdtt')
                    sys.exit(0)
                if name=='systemctl':
                    if args[0]=='show':
                        if not (root/'etc/systemd/system/wdtt.service').exists(): sys.exit(1)
                        print('0')
                    elif args[0]=='is-active':
                        active=(root/'active').exists()
                        print('active' if active else 'inactive');sys.exit(0 if active else 3)
                    elif args[0] in ('start','restart'): (root/'active').write_text('1')
                    elif args[0]=='stop':
                        if (root/'fail-stop').exists(): sys.exit(1)
                        (root/'active').unlink(missing_ok=True)
                    sys.exit(0)
                if name=='ip':
                    if args[:3]==['-o','link','show']:
                        print('1: lo: <LOOPBACK>')
                        if (root/'sys/class/net/wdtt0').exists(): print('2: wdtt0: <UP>')
                    elif args[:3]==['link','del','wdtt0']: (root/'sys/class/net/wdtt0').rmdir()
                    else: sys.exit(2)
                    sys.exit(0)
                if name=='nft':
                    if args==['-a','list','ruleset'] and (root/'nft-rules').exists(): print((root/'nft-rules').read_text())
                    sys.exit(0)
                rules=json.loads((root/'rules.json').read_text())
                if name=='iptables-save':
                    if (root/'fail-inspection').exists(): sys.exit(1)
                    print('*filter\n:INPUT ACCEPT [0:0]')
                    for rule in rules: print('-A INPUT -p udp --dport '+str(rule['port'])+' -m comment --comment '+rule['tag']+' -j ACCEPT')
                    print('COMMIT');sys.exit(0)
                if name=='iptables':
                    if args==['--version']:
                        print('iptables v1.8 (nf_tables)' if (root/'nft-compat').exists() else 'iptables v1.8 (legacy)');sys.exit(0)
                    table=args[args.index('-t')+1] if '-t' in args else 'filter'
                    if '-C' in args or '-I' in args:
                        tag=args[args.index('--comment')+1]; port=int(args[args.index('--dport')+1])
                        exists=any(rule['tag']==tag and rule['port']==port for rule in rules)
                        if '-C' in args: sys.exit(0 if exists else 1)
                        rules.insert(0,{'tag':tag,'port':port})
                        (root/'rules.json').write_text(json.dumps(rules));sys.exit(0)
                    if '-L' in args:
                        chain=args[args.index('-L')+1]
                        if table=='filter' and chain=='INPUT':
                            for index,rule in enumerate(rules,1): print(str(index)+' ACCEPT udp /* '+rule['tag']+' */')
                        sys.exit(0)
                    if '-D' in args:
                        if (root/'fail-delete').exists():sys.exit(1)
                        index=int(args[-1])-1;rules.pop(index)
                        (root/'rules.json').write_text(json.dumps(rules));sys.exit(0)
                sys.exit(2)
            """.trimIndent() + "\n")
            mock.setExecutable(true)
            for (name in listOf("systemctl", "ip", "iptables", "iptables-save", "nft", "findmnt"))
                Files.createSymbolicLink(file("bin/$name").toPath(), mock.toPath())
        }
        fun run(script: String): Pair<Int, String> {
            val process = ProcessBuilder("bash", "-c", script).redirectErrorStream(true).apply {
                environment()["PATH"] = file("bin").path + ":" + System.getenv("PATH")
                environment()["WDTT_FIXTURE_ROOT"] = root.path
            }.start()
            assertTrue("shell test timeout", process.waitFor(15, TimeUnit.SECONDS))
            return process.exitValue() to process.inputStream.bufferedReader().readText()
        }
        override fun close() { root.deleteRecursively() }
    }


    @Test fun `uninstall retains a complete private backup and does not block a new install on historical sysctl`() = Fixture().use { f ->
        f.write("etc/sysctl.d/99-wdtt.conf", "operator-edited-settings")
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(result.second, 0, result.first)
        assertTrue(parseServerUninstallOutcome(result.second).networkSettingsRemain)
        assertEquals("operator-edited-settings", f.file("etc/sysctl.d/99-wdtt.conf").readText())
        val copy = f.file("var/tmp").listFiles()!!.single { it.name.startsWith("wdtt-plus-uninstall-backup.") }
        assertEquals("synthetic-database", File(copy, "config/passwords.json").readText())
        assertTrue(File(copy, "checksums").isFile)
        val probe = f.run(serverInstallationTraceProbeScript(f.root.path))
        assertEquals(probe.second, 0, probe.first)
        assertTrue(probe.second, probe.second.contains("WDTT_INSTALL_TRACE=0\n"))
        assertTrue(probe.second, probe.second.contains("SYSCTL=1\n"))
    }

    @Test fun `unknown surviving interface is retained with backup and marked unit for retry`() = Fixture().use { f ->
        f.file("sys/class/net/wdtt0").mkdirs()
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertNotEquals(0, result.first)
        assertTrue(f.file("sys/class/net/wdtt0").exists())
        assertTrue(f.file("etc/systemd/system/wdtt.service").exists())
        assertTrue(f.config.exists())
        f.file("sys/class/net/wdtt0").delete()
        val retried = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(retried.second, 0, retried.first)
    }

    @Test fun `failed uninstall snapshot restarts the original service and keeps its files`() = Fixture().use { f ->
        f.write("bin/cp", "#!/bin/sh\nexit 65\n").setExecutable(true)
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertNotEquals(0, result.first)
        assertTrue(f.file("active").exists())
        assertTrue(f.file("etc/systemd/system/wdtt.service").exists())
        assertTrue(f.file("usr/local/bin/wdtt-server").exists())
        assertEquals("synthetic-database", f.file("etc/wdtt/passwords.json").readText())
        assertFalse(result.second.contains("WDTT_UNINSTALL_RESULT="))
        f.file("bin/cp").delete()
        val retried = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(retried.second, 0, retried.first)
    }

    @Test fun `retained manual archives do not block removal retry or future app deploy`() = Fixture().use { f ->
        f.write("var/lib/wdtt-server-installer/backups/archived/operator-copy", "keep-this-copy")
        val script = serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path)
        repeat(2) {
            val result = f.run(script)
            assertEquals(result.second, 0, result.first)
            assertTrue(parseServerUninstallOutcome(result.second).installerStateRemains)
            val probe = f.run(serverInstallationTraceProbeScript(f.root.path))
            assertTrue(probe.second, probe.second.contains("WDTT_INSTALL_TRACE=0\n"))
            assertEquals("keep-this-copy", f.file("var/lib/wdtt-server-installer/backups/archived/operator-copy").readText())
        }
    }

    @Test fun `full removal verifies clean state preserves foreign rules and can repeat`() = Fixture().use { f ->
        val script = serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path)
        val (exit, output) = f.run(script)
        assertEquals(output, 0, exit)
        assertEquals("success", parseServerUninstallOutcome(output).message)
        assertFalse(f.config.exists()); assertFalse(f.file("run/wdtt").exists())
        assertFalse(f.file("usr/local/bin/wdtt-server").exists())
        assertTrue(f.file("rules.json").readText().contains("FOREIGN_CONTROL"))
        assertFalse(f.file("rules.json").readText().contains("WDTT_"))
        val repeated = f.run(script)
        assertEquals(repeated.second, 0, repeated.first)
        assertEquals("success", parseServerUninstallOutcome(repeated.second).message)
    }

    @Test fun `empty installer directory never masquerades as configuration`() = Fixture().use { f ->
        f.file("var/lib/wdtt-server-installer").mkdirs()
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(result.second, 0, result.first)
        val probe = f.run(serverInstallationTraceProbeScript(f.root.path))
        assertEquals(probe.second, 0, probe.first)
        assertTrue(probe.second.contains("CONFIG_DIR=0\n"))
        assertTrue(probe.second.contains("INSTALLER_STATE=0\n"))
        assertTrue(probe.second.contains("WDTT_INSTALL_TRACE=0\n"))
    }

    @Test fun `preserve keeps every operator file database key and safe nested link`() = Fixture().use { f ->
        val outside = f.write("outside", "outside-data")
        Files.createSymbolicLink(f.file("etc/wdtt/operator-link").toPath(), outside.toPath())
        Files.createSymbolicLink(f.file("etc/wdtt/.android-deploy-preserved.new").toPath(), outside.toPath())
        val before = listOf("passwords.json", "wg-keys.dat", "operator.conf").associateWith { File(f.config, it).readText() }
        val result = f.run(serverUninstallScript(ServerUninstallMode.PreserveData, asset("server-uninstall.sh"), f.root.path))
        assertEquals(result.second, 0, result.first)
        assertTrue(parseServerUninstallOutcome(result.second).preserved)
        before.forEach { (name, value) -> assertEquals(value, File(f.config, name).readText()) }
        assertTrue(Files.isSymbolicLink(f.file("etc/wdtt/operator-link").toPath()))
        assertEquals("outside-data", outside.readText())
        val full = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(full.second, 0, full.first)
        assertEquals("outside-data", outside.readText())
    }

    @Test fun `historical comments alone never authorize deleting firewall rules`() = Fixture().use { f ->
        f.write("rules.json", """[{"tag":"WDTT_MANAGED","port":62000},{"tag":"WDTT_MIRRORED","port":22},{"tag":"WDTT_MIRRORED_OWNED","port":62222},{"tag":"FOREIGN_CONTROL","port":59999}]""")
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(result.second, 0, result.first)
        val outcome = parseServerUninstallOutcome(result.second)
        assertEquals(3, outcome.legacyRuleCount); assertNotEquals("success", outcome.message)
        assertTrue(f.file("rules.json").readText().contains("WDTT_MIRRORED\""))
        assertTrue(f.file("rules.json").readText().contains("WDTT_MIRRORED_OWNED"))
    }

    @Test fun `marked partial install is removable without inventing missing data`() = Fixture().use { f ->
        f.file("usr/local/bin/wdtt-server").delete(); f.file("etc/wdtt/wg-keys.dat").delete()
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(result.second, 0, result.first)
        assertFalse(f.config.exists())
    }

    @Test fun `complete removal checks every probe flag without a broken pipe`() = Fixture().use { f ->
        // The real inspection remains intact; extra output makes an early-exit
        // grep deterministically close a pipe before its producer has finished.
        val script = serverUninstallScript(ServerUninstallMode.RemoveAll, "", f.root.path) +
            "\nwdtt_uninstall_inspect() {\n" + serverInstallationTraceProbeScript(f.root.path) +
            "\nprintf '%100000s\\n' ''\n}\n" + asset("server-uninstall.sh")
        val result = f.run(script)
        assertEquals(result.second, 0, result.first)
        assertEquals("success", parseServerUninstallOutcome(result.second).message)
        assertFalse(f.config.exists())
    }

    @Test fun `reinstall never mirrors firewall ports without their source restrictions`() = Fixture().use { f ->
        f.write("nft-rules", """
            tcp dport 22 accept comment "WDTT_MANAGED"
            udp dport 62000 accept comment "WDTT_MANAGED"
            udp dport 62001 accept comment "WDTT_MIRRORED"
            udp dport 62222 accept comment "WDTT_MIRRORED_OWNED"
            tcp dport 63333 accept comment "FOREIGN_CONTROL"
        """.trimIndent())
        // Source the real deploy functions, with no installer main invocation.
        val functions = asset("deploy.sh").substringBeforeLast("\nmain \"$@\"")
        val script = functions + "\nFW_BACKEND=iptables\nlog_info() { :; }\n" +
            "mirror_existing_firewall_ports_to_iptables\nmirror_existing_firewall_ports_to_iptables\n"
        val result = f.run(script)
        assertEquals(result.second, 0, result.first)
        val rules = f.file("rules.json").readText()
        assertEquals(0, Regex("63333").findAll(rules).count())
        assertEquals(0, Regex("WDTT_MIRRORED_OWNED").findAll(rules).count())
        assertFalse(rules.contains("62001")); assertFalse(rules.contains("\"port\": 22"))
        val removal = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(removal.second, 0, removal.first)
        assertTrue(f.file("rules.json").readText().contains("FOREIGN_CONTROL"))
        assertFalse(f.file("rules.json").readText().contains("WDTT_"))
    }

    @Test fun `probe reports every kind of remnant by its own name`() = Fixture().use { f ->
        val removal = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertEquals(removal.second, 0, removal.first)
        f.file("var/lib/wdtt-server-installer").mkdirs()
        var probe = f.run(serverInstallationTraceProbeScript(f.root.path))
        assertTrue(probe.second.contains("WDTT_INSTALL_TRACE=0\n"))
        f.file("sys/class/net/wdtt0").mkdirs()
        f.write("var/lib/wdtt-server-installer/operator-note", "unowned")
        probe = f.run(serverInstallationTraceProbeScript(f.root.path))
        assertEquals(probe.second, 0, probe.first)
        for (flag in listOf("CONFIG_DIR=0", "ACCESS_DB=0", "INTERFACE=1", "INSTALLER_STATE=1", "WDTT_INSTALL_TRACE=1"))
            assertTrue(probe.second, probe.second.contains("$flag\n"))
    }

    @Test fun `iptables nft view without comments is never mirrored back into itself`() = Fixture().use { f ->
        f.write("nft-compat", "1")
        f.write("nft-rules", """
            table ip filter {
              chain INPUT {
                tcp dport 22 counter packets 0 bytes 0 accept
                udp dport 62000 counter packets 0 bytes 0 accept
              }
            }
            table inet operator {
              chain input {
                tcp dport 63333 accept
              }
            }
            table inet wdtt {
              chain input {
                udp dport 62001 accept
              }
            }
        """.trimIndent())
        val functions = asset("deploy.sh").substringBeforeLast("\nmain \"$@\"")
        val result = f.run(functions + "\nFW_BACKEND=iptables\nlog_info() { :; }\nmirror_existing_firewall_ports_to_iptables\n")
        assertEquals(result.second, 0, result.first)
        val rules = f.file("rules.json").readText()
        assertEquals(0, Regex("63333").findAll(rules).count())
        assertEquals(0, Regex("62000").findAll(rules).count())
        assertFalse(rules.contains("62001"))
        assertFalse(rules.contains("\"port\": 22"))
    }

    @Test fun `service failure firewall read failure and rule deletion failure never report success`() {
        for (failure in listOf("fail-stop", "fail-inspection")) Fixture().use { f ->
            f.write(failure, "1")
            val script = serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path)
            val result = f.run(script)
            assertNotEquals(result.second, 0, result.first)
            assertFalse(result.second.contains("WDTT_UNINSTALL_RESULT="))
            assertTrue(f.file("etc/systemd/system/wdtt.service").exists())
            assertTrue(f.config.exists())
            f.file(failure).delete()
            val retried = f.run(script)
            assertEquals(retried.second, 0, retried.first)
        }
    }

    @Test fun `manual owner pending transaction and unsafe config root prevent mutation`() {
        for (conflict in listOf("manual", "transaction", "symlink")) Fixture().use { f ->
            when (conflict) {
                "manual" -> f.write("var/lib/wdtt-server-installer/ownership", "foreign-owner")
                "transaction" -> f.file("var/tmp/wdtt-plus-update-backup").mkdirs()
                else -> { f.config.renameTo(f.file("protected-config")); Files.createSymbolicLink(f.config.toPath(), f.file("protected-config").toPath()) }
            }
            val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
            assertNotEquals(result.second, 0, result.first)
            assertTrue(f.file("active").exists())
            assertTrue(f.file("etc/systemd/system/wdtt.service").exists())
            assertFalse(f.file("events").takeIf(File::exists)?.readText().orEmpty().contains("systemctl ['stop'"))
        }
    }

    @Test fun `another process sharing the binary is never killed or modified`() = Fixture().use { f ->
        val process = f.file("proc/123").apply { mkdirs() }
        Files.createSymbolicLink(File(process, "exe").toPath(), f.file("usr/local/bin/wdtt-server").toPath())
        File(process, "cmdline").writeText("wdtt-server\u0000-config-dir\u0000/other-server\u0000")
        val result = f.run(serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path))
        assertNotEquals(result.second, 0, result.first)
        assertTrue(f.file("active").exists()); assertTrue(f.config.exists())
    }

    @Test fun `an active management lock blocks removal and releasing it allows retry`() = Fixture().use { f ->
        val script = serverUninstallScript(ServerUninstallMode.RemoveAll, asset("server-uninstall.sh"), f.root.path)
        val held = f.run("flock ${shellQuote(f.file("run/lock/wdtt-plus-update.lock").path)} bash -c ${shellQuote(script)}")
        assertEquals(held.second, 75, held.first)
        assertTrue(f.file("active").exists()); assertTrue(f.config.exists())
        val retried = f.run(script)
        assertEquals(retried.second, 0, retried.first)
    }

    @Test fun `incomplete or duplicate final report cannot be treated as success`() {
        for (bad in listOf("", "WDTT_UNINSTALL_RESULT=removed\n", "WDTT_UNINSTALL_RESULT=removed\nWDTT_UNINSTALL_RESULT=removed\nWDTT_UNINSTALL_LEGACY_RULES=0\nWDTT_UNINSTALL_INSTALLER_STATE=0\n"))
            assertTrue(runCatching { parseServerUninstallOutcome(bad) }.isFailure)
    }
}
