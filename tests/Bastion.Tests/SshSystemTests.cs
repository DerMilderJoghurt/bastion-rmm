using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Auswertung von Switches und Firewalls über SSH (ab 0.83.0). Die Ausgaben sind nach den Handbüchern der Hersteller nachgestellt, mit Adressen aus den Beispielbereichen.</summary>
public class SshSystemTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Spielt ein Gerät: Es kennt nur diese Befehle, bei allen anderen meldet es einen Fehler.</summary>
    private static SshReading Read(string key, string unknown, params (string Command, string Output)[] knows)
    {
        var system = SshSystems.Find(key)!;
        var version = knows.First(k => k.Command.Contains("version", StringComparison.Ordinal) || k.Command == "get system status").Output;
        Assert.Same(system, SshSystems.All.First(s => s.Recognizes(version)));
        foreach (var (command, _) in knows) Assert.Contains(system.Steps, s => s.Text == command);
        return system.Read([.. system.Steps.Select(s => new SshStepResult(knows.FirstOrDefault(k => k.Command == s.Text).Output?.ReplaceLineEndings("\n") ?? unknown))], At)!;
    }

    private static SnmpInterfaceDto Port(SshReading r, string name) => Assert.Single(r.Interfaces!, p => p.Name == name);

    [Fact]
    public void Cisco_ios()
    {
        var r = Read("ios", "            ^\n% Invalid input detected at '^' marker.\n",
            ("show version", """
                Cisco IOS Software, C2960X Software (C2960X-UNIVERSALK9-M), Version 15.2(7)E3, RELEASE SOFTWARE (fc3)
                Technical Support: http://www.cisco.com/techsupport

                ROM: Bootstrap program is C2960X boot loader
                switch-keller uptime is 1 year, 2 weeks, 3 days, 4 hours, 5 minutes
                System returned to ROM by power-on
                cisco WS-C2960X-24TS-L (APM86XXX) processor (revision A0) with 524288K bytes of memory.
                Processor board ID FOC0000X0AB
                Model number                    : WS-C2960X-24TS-L
                System serial number            : FOC0000X0AA
                """),
            ("show interfaces", """
                Vlan1 is administratively down, line protocol is down 
                  Hardware is EtherSVI, address is 0200.5e10.0040 (bia 0200.5e10.0040)
                  MTU 1500 bytes, BW 1000000 Kbit/sec, DLY 10 usec, 
                     0 packets input, 0 bytes, 0 no buffer
                     0 packets output, 0 bytes, 0 underruns
                GigabitEthernet1/0/1 is up, line protocol is up (connected) 
                  Hardware is Gigabit Ethernet, address is 0200.5e10.0001 (bia 0200.5e10.0001)
                  Description: Uplink Serverraum
                  MTU 1500 bytes, BW 1000000 Kbit/sec, DLY 10 usec, 
                  Full-duplex, 1000Mb/s, media type is 10/100/1000BaseTX
                  Input queue: 0/75/7/0 (size/max/drops/flushes); Total output drops: 12
                  5 minute input rate 4000 bits/sec, 5 packets/sec
                     1893012 packets input, 9876543210 bytes, 0 no buffer
                     Received 21 broadcasts (11 multicasts)
                     3 input errors, 2 CRC, 0 frame, 0 overrun, 0 ignored
                     2893012 packets output, 19876543210 bytes, 0 underruns
                     4 output errors, 0 collisions, 1 interface resets
                GigabitEthernet1/0/2 is down, line protocol is down (notconnect) 
                  Hardware is Gigabit Ethernet, address is 0200.5e10.0002 (bia 0200.5e10.0002)
                  Auto-duplex, Auto-speed, media type is 10/100/1000BaseTX
                     0 packets input, 0 bytes, 0 no buffer
                     0 packets output, 0 bytes, 0 underruns
                Port-channel1 is up, line protocol is up (connected) 
                  Full-duplex, 1000Mb/s, link type is auto, media type is N/A
                     5 packets input, 500 bytes, 0 no buffer
                     6 packets output, 600 bytes, 0 underruns
                """),
            ("show processes cpu | include CPU utilization", "CPU utilization for five seconds: 12%/0%; one minute: 9%; five minutes: 8%"),
            ("show processes memory | include Total:", "Processor Pool Total:  400000000 Used:  100000000 Free:  300000000\n      I/O Pool Total:   33554432 Used:   20000000 Free:   13554432"),
            ("show environment all", """
                SWITCH FAN is OK
                FAN 1 is OK
                FAN 2 is FAULTY
                FAN PS-2 is NOT PRESENT
                SYSTEM TEMPERATURE is OK
                System Temperature Value: 41 Degree Celsius
                System Temperature State: GREEN
                Yellow Threshold : 66 Degree Celsius
                Red Threshold    : 76 Degree Celsius
                """),
            ("show environment power all", """
                SW  PID                 Serial#     Status           Sys Pwr  PoE Pwr  Watts
                --  ------------------  ----------  ---------------  -------  -------  -----
                1A  PWR-C1-715WAC       ART0000F0AA OK               Good     Good     715  
                1B  PWR-C1-715WAC       ART0000F0AB No Input Power   Bad      Bad      715
                2A  Not Present
                """));
        Assert.Equal(new SshFacts("ios", "WS-C2960X-24TS-L", "Cisco IOS 15.2(7)E3", "FOC0000X0AA"), r.Facts);
        Assert.Equal(("switch-keller", 31_536_000L + 2 * 604_800 + 3 * 86_400 + 4 * 3600 + 300), (r.System.Name, r.System.UptimeSeconds));
        Assert.Equal(["Vlan1", "GigabitEthernet1/0/1", "GigabitEthernet1/0/2", "Port-channel1"], r.Interfaces!.Select(p => p.Name));
        Assert.True(Port(r, "GigabitEthernet1/0/1") is { Alias: "Uplink Serverraum", Type: 6, Speed: 1_000_000_000, Mac: "02:00:5E:10:00:01", Enabled: true, Status: "up", InBytes: 9876543210, OutBytes: 19876543210, InErrors: 3, OutErrors: 4, InDiscards: 7, OutDiscards: 12, FullDuplex: true });
        Assert.True(Port(r, "GigabitEthernet1/0/2") is { Enabled: true, Status: "down", Speed: 0, FullDuplex: null });
        Assert.True(Port(r, "Vlan1") is { Enabled: false, Status: "down", Type: 135 });
        Assert.Equal(161, Port(r, "Port-channel1").Type);
        Assert.True(r.Load is { Cpu: 9, MemoryUsed: 100_000_000, MemoryTotal: 400_000_000, Temperature: 41 });
        Assert.Equal(["fan FAN 1 ok", "fan FAN 2 bad", "power Netzteil 1A ok", "power Netzteil 1B bad"], Parts(r).Where(p => !p.Contains("SWITCH FAN")));
    }

    private static IEnumerable<string> Parts(SshReading r) => r.Load!.Parts!.Select(p => $"{p.Kind} {p.Name} {p.Level}");

    [Fact]
    public void Cisco_ios_without_rights_still_shows_what_it_may()
    {
        var r = Read("ios", "% Invalid input detected at '^' marker.", ("show version", "Cisco IOS XE Software, Version 17.03.04\nCisco IOS Software [Amsterdam], Catalyst L3 Switch Software (CAT9K_IOSXE), Version 17.3.4, RELEASE SOFTWARE (fc3)\nsw1 uptime is 5 minutes\n"));
        Assert.Equal("Cisco IOS XE 17.03.04", r.Facts.Version);
        Assert.Null(r.Interfaces);
        Assert.True(r.Load is { Cpu: null, MemoryTotal: null, Temperature: null });
        Assert.Empty(r.Load!.Parts!);
    }

    [Fact]
    public void Cisco_nexus()
    {
        var r = Read("nxos", "% Invalid command at '^' marker.",
            ("show version", """
                Cisco Nexus Operating System (NX-OS) Software
                Software
                  BIOS: version 07.69
                  NXOS: version 9.3(8)
                Hardware
                  cisco Nexus9000 C93180YC-EX chassis 
                  Intel(R) Xeon(R) CPU  @ 1.80GHz with 24634036 kB of memory.
                  Processor Board ID FDO00000AAA
                  Device name: core1
                Kernel uptime is 100 day(s), 3 hour(s), 5 minute(s), 3 second(s)
                """),
            ("show interface", """
                mgmt0 is up
                admin state is up,
                  Hardware: GigabitEthernet, address: 0200.5e10.0010 (bia 0200.5e10.0010)
                  full-duplex, 1000 Mb/s
                  Rx
                    100 input packets 50 unicast packets 30 multicast packets
                    20 broadcast packets 12345 bytes
                  Tx
                    90 output packets 60 unicast packets 20 multicast packets
                    10 broadcast packets 54321 bytes
                Ethernet1/1 is up
                admin state is up, Dedicated Interface
                  Hardware: 1000/10000/25000 Ethernet, address: 0200.5e10.0011 (bia 0200.5e10.0011)
                  Description: Server 1
                  full-duplex, 10 Gb/s, media type is 10G
                  RX
                    1 unicast packets  2 multicast packets  3 broadcast packets
                    6 input packets  777 bytes
                    0 jumbo packets  0 storm suppression bytes
                    1 input error  0 short frame  0 overrun   0 underrun  0 ignored
                    0 input with dribble  5 input discard
                  TX
                    9 output packets  888 bytes
                    2 output error  0 collision  0 deferred  0 late collision
                    0 lost carrier  0 no carrier  0 babble  6 output discard
                Ethernet1/2 is down (Administratively down)
                admin state is down, Dedicated Interface
                  Hardware: 1000/10000/25000 Ethernet, address: 0200.5e10.0012 (bia 0200.5e10.0012)
                """),
            ("show system resources", "Load average:   1 minute: 0.50\nCPU states  :   2.50% user,   1.00% kernel,   96.50% idle\nMemory usage:   8000K total,   3000K used,   5000K free"),
            ("show environment", """
                Fan:
                ------------------------------------------------------
                Fan             Model                Hw     Direction       Status
                ------------------------------------------------------
                Fan1(sys_fan1)  NXA-FAN-30CFM-F      --     front-to-back   Ok
                Fan2(sys_fan2)  NXA-FAN-30CFM-F      --     front-to-back   Failure

                Power Supply:
                Supply    Model                    Output     Capacity    Status
                1        NXA-PAC-650W-PI            112 W         650 W     Ok
                2        NXA-PAC-650W-PI              0 W         650 W     Shutdown

                Temperature:
                Module   Sensor        MajorThresh   MinorThres   CurTemp     Status
                1        FRONT           80              70          26         Ok
                1        CPU             90              80          44         Ok
                """));
        Assert.Equal(new SshFacts("nxos", "Cisco Nexus9000 C93180YC-EX", "Cisco NX-OS 9.3(8)", "FDO00000AAA"), r.Facts);
        Assert.Equal(("core1", 100L * 86400 + 3 * 3600 + 303), (r.System.Name, r.System.UptimeSeconds));
        Assert.True(Port(r, "mgmt0") is { InBytes: 12345, OutBytes: 54321, Status: "up", Speed: 1_000_000_000 });
        Assert.True(Port(r, "Ethernet1/1") is { Alias: "Server 1", InBytes: 777, OutBytes: 888, InErrors: 1, OutErrors: 2, InDiscards: 5, OutDiscards: 6, Speed: 10_000_000_000, Mac: "02:00:5E:10:00:11" });
        Assert.True(Port(r, "Ethernet1/2") is { Enabled: false, Status: "down" });
        Assert.True(r.Load is { Cpu: 3.5, MemoryUsed: 3000 * 1024, MemoryTotal: 8000 * 1024, Temperature: 44 });
        Assert.Equal(["fan Fan1(sys_fan1) ok", "fan Fan2(sys_fan2) bad", "power Netzteil 1 ok", "power Netzteil 2 bad"], Parts(r));
    }

    [Fact]
    public void Cisco_asa()
    {
        var r = Read("asa", "ERROR: % Invalid input detected at '^' marker.",
            ("show version", "Cisco Adaptive Security Appliance Software Version 9.12(4)\n\nfw1 up 23 days 4 hours\n\nHardware:   ASA5506, 4096 MB RAM, CPU Atom C2000 series 1250 MHz, 1 CPU (4 cores)\nSerial Number: JAD000000AA\n"),
            ("show interface", """
                Interface GigabitEthernet1/1 "outside", is up, line protocol is up
                  Hardware is Accelerator rev01, BW 1000 Mbps, DLY 10 usec
                	Auto-Duplex(Full-duplex), Auto-Speed(1000 Mbps)
                	MAC address 0200.5e10.0020, MTU 1500
                	1000 packets input, 5000 bytes, 0 no buffer
                	1 input errors, 0 CRC, 0 frame, 0 overrun, 0 ignored, 0 abort
                	2000 packets output, 6000 bytes, 0 underruns
                	0 output errors, 0 collisions, 1 interface resets
                Interface GigabitEthernet1/2 "", is administratively down, line protocol is down
                """),
            ("show cpu usage", "CPU utilization for 5 seconds = 3%; 1 minute: 4%; 5 minutes: 2%"),
            ("show memory", "Free memory:        3000000000 bytes (75%)\nUsed memory:        1000000000 bytes (25%)\n-------------     ------------------\nTotal memory:       4000000000 bytes (100%)"));
        Assert.Equal(new SshFacts("asa", "Cisco ASA5506", "Cisco ASA 9.12(4)", "JAD000000AA"), r.Facts);
        Assert.True(Port(r, "GigabitEthernet1/1") is { Alias: "outside", Status: "up", InBytes: 5000, OutBytes: 6000, InErrors: 1, Speed: 1_000_000_000, Mac: "02:00:5E:10:00:20", FullDuplex: true });
        Assert.True(Port(r, "GigabitEthernet1/2") is { Alias: null, Enabled: false });
        Assert.True(r.Load is { Cpu: 4, MemoryUsed: 1_000_000_000, MemoryTotal: 4_000_000_000 });
        Assert.Equal(23L * 86400 + 4 * 3600, r.System.UptimeSeconds);
    }

    [Fact]
    public void Cisco_small_business()
    {
        var r = Read("ciscosb", "% Unrecognized command",
            ("show version", "Active-image: flash://system/images/image_tesla_Sx350_Release_version_2.5.9.54.bin\n  Version: 2.5.9.54\n  MD5 Digest: 0123456789abcdef\n  Date: 01-Jan-2023\n"),
            ("show system", """
                System Description:                       SG350-10 10-Port Gigabit Managed Switch
                System Up Time (days,hour:min:sec):       12,03:04:05
                System Contact:
                System Name:                              sw-buero
                System Location:                          Flur
                System MAC Address:                       02:00:5e:10:00:30
                """),
            ("show system id", "Serial number :  PSZ00000AAA"),
            ("show interfaces status", """
                                                             Flow Link          Back   Mdix
                Port     Type         Duplex  Speed Neg      ctrl State       Pressure Mode
                -------- ------------ ------  ----- -------- ---- ----------- -------- -------
                gi1      1G-Copper    Full    1000  Enabled  Off  Up          Disabled On     
                gi2      1G-Copper      --      --     --     --  Down           --     --    

                                                          Flow    Link        
                Ch       Type    Duplex  Speed  Neg      control  State       
                -------- ------- ------  -----  -------- -------  ----------- 
                Po1         --     --      --      --       --    Not Present 
                """),
            ("show interfaces configuration", """
                                                           Flow    Admin     Back   Mdix
                Port     Type         Duplex  Speed  Neg      control  State   Pressure Mode
                -------- ------------ ------  -----  -------- -------  -----   -------- ----
                gi1      1G-Copper    Full    1000   Enabled  Off      Up      Disabled Auto
                gi2      1G-Copper    Full    1000   Enabled  Off      Down    Disabled Auto
                """),
            ("show interfaces description", "Port      Description\n-------   -----------\ngi1       Uplink\ngi2       \n"),
            ("show interfaces counters", """
                      Port       InUcastPkts  InMcastPkts  InBcastPkts    InOctets   
                ---------------- ------------ ------------ ------------ ------------ 
                      gi1             1            2            3         123456789012   
                      gi2             0            0            0            0       

                      Port       OutUcastPkts OutMcastPkts OutBcastPkts  OutOctets   
                ---------------- ------------ ------------ ------------ ------------ 
                      gi1             4            5            6          987654321   
                      gi2             0            0            0            0       
                """),
            ("show cpu utilization", "CPU utilization service is on.\n\nCPU utilization\n-------------------------\nfive seconds: 5%; one minute: 3%; five minutes: 3%"));
        Assert.Equal(new SshFacts("ciscosb", "SG350-10 10-Port Gigabit Managed Switch", "2.5.9.54", "PSZ00000AAA"), r.Facts);
        Assert.Equal(("sw-buero", 12L * 86400 + 3 * 3600 + 4 * 60 + 5), (r.System.Name, r.System.UptimeSeconds));
        Assert.Equal(["gi1", "gi2"], r.Interfaces!.Select(p => p.Name));
        Assert.True(Port(r, "gi1") is { Alias: "Uplink", Status: "up", Enabled: true, Speed: 1_000_000_000, InBytes: 123456789012, OutBytes: 987654321, FullDuplex: true });
        Assert.True(Port(r, "gi2") is { Alias: null, Status: "down", Enabled: false });
        Assert.Equal(3, r.Load!.Cpu);
    }

    [Fact]
    public void Arista()
    {
        var r = Read("eos", "% Invalid input",
            ("show version", """
                Arista DCS-7050TX-64-F
                Hardware version: 01.11
                Serial number: JPE00000000
                Hardware MAC address: 0200.5e10.0050
                System MAC address: 0200.5e10.0050

                Software image version: 4.27.3F
                Architecture: i686

                Uptime: 2 weeks, 3 days, 4 hours and 5 minutes
                Total memory: 3982512 kB
                Free memory: 2982512 kB
                """),
            ("show hostname", "Hostname: leaf1\nFQDN:     leaf1.example.com"),
            ("show interfaces", """
                Ethernet1 is up, line protocol is up (connected)
                  Hardware is Ethernet, address is 0200.5e10.0051 (bia 0200.5e10.0051)
                  Description: Spine
                  Ethernet MTU 9214 bytes , BW 10000000 kbit
                  Full-duplex, 10Gb/s, auto negotiation: off, uni-link: n/a
                     100 packets input, 2000 bytes
                     Received 0 broadcasts, 10 multicast
                     0 runts, 0 giants
                     7 input errors, 0 CRC, 0 alignment, 0 symbol, 8 input discards
                     0 PAUSE input
                     200 packets output, 3000 bytes
                     9 output errors, 0 collisions
                     0 late collision, 0 deferred, 10 output discards
                Ethernet2 is administratively down, line protocol is notpresent (notpresent)
                  Hardware is Ethernet, address is 0200.5e10.0052 (bia 0200.5e10.0052)
                """),
            ("show processes top once | include Cpu", "%Cpu(s):  5.0 us,  1.0 sy,  0.0 ni, 93.5 id,  0.0 wa,  0.0 hi,  0.5 si,  0.0 st"),
            ("show environment temperature", """
                System temperature status is: Ok
                                                                          Alert  Critical
                Sensor  Description              Temperature   Setpoint  Threshold Threshold
                ------- ------------------------ ------------- --------- --------- ---------
                1       Cpu temp sensor                43.000C      N/A       95C      100C
                """),
            ("show environment cooling", "System cooling status is: Ok\nAmbient temperature: 22C"),
            ("show environment power", """
                Power                             Input  Output   Output
                Supply Model            Capacity Current Current  Power   Status
                ------ ---------------- -------- ------- -------- ------- ----------
                1      PWR-460AC-F          460W   0.25A    4.00A   48.1W Ok
                2      PWR-460AC-F          460W   0.00A    0.00A    0.0W Power Loss
                """));
        Assert.Equal(new SshFacts("eos", "Arista DCS-7050TX-64-F", "Arista EOS 4.27.3F", "JPE00000000"), r.Facts);
        Assert.Equal(("leaf1", 17L * 86400 + 4 * 3600 + 300), (r.System.Name, r.System.UptimeSeconds));
        Assert.True(Port(r, "Ethernet1") is { Alias: "Spine", Speed: 10_000_000_000, InBytes: 2000, OutBytes: 3000, InErrors: 7, OutErrors: 9, InDiscards: 8, OutDiscards: 10 });
        Assert.True(Port(r, "Ethernet2") is { Enabled: false, Status: "down" });
        Assert.True(r.Load is { Cpu: 6.5, MemoryUsed: 1_000_000L * 1024, Temperature: 43 });
        Assert.Equal(["fan Kühlung ok", "power Netzteil 1 ok", "power Netzteil 2 bad"], Parts(r));
    }

    private const string ProCurveVersion = "Image stamp:    /ws/swbuildm/rel_yakima_qaoff/code/build/bom(swbuildm_rel)\n                Jan  1 2023 00:00:00\n                YA.16.11.0010\n                123\nBoot Image:     Primary\n";
    private const string ProCurveSystem = """
         Status and Counters - General System Information

          System Name        : sw-lager                                      
          System Contact     : IT                                            
          System Location    :                                               

          MAC Age Time (sec) : 300    

          Time Zone          : 60   
          Daylight Time Rule : None                      

          Software revision  : YA.16.11.0010        Base MAC Addr      : 02005e-100060    
          ROM Version        : YA.15.20             Serial Number      : CN00000000  

          Up Time            : 45 days              Memory   - Total   : 100,000,000 
          CPU Util (%)       : 7                               Free    : 60,000,000  
        """;

    [Fact]
    public void ProCurve_counts_with_walkmib()
    {
        var r = Read("procurve", "Invalid input: walkMIB", ("show version", ProCurveVersion), ("show system", ProCurveSystem),
            ("show modules", " Status and Counters - Module Information\n\n  Chassis: 2530-24G  J9776A         Serial Number:   CN00000000\n"),
            ("walkMIB ifDescr ifType ifAdminStatus ifOperStatus ifHighSpeed ifPhysAddress ifHCInOctets ifHCOutOctets ifInErrors ifOutErrors ifInDiscards ifOutDiscards ifAlias", """
                ifDescr.1 = 1
                ifType.1 = 6
                ifAdminStatus.1 = 1
                ifOperStatus.1 = 1
                ifHighSpeed.1 = 1000
                ifPhysAddress.1 = 02 00 5e 10 00 61
                ifHCInOctets.1 = 34714818
                ifHCOutOctets.1 = 44714818
                ifInErrors.1 = 2
                ifOutErrors.1 = 0
                ifInDiscards.1 = 0
                ifOutDiscards.1 = 5
                ifAlias.1 = Drucker
                ifDescr.2 = 2
                ifType.2 = 6
                ifAdminStatus.2 = 2
                ifOperStatus.2 = 2
                ifHighSpeed.2 = 0
                ifHCInOctets.2 = 0
                ifHCOutOctets.2 = 0
                ifAlias.2 = 
                ifDescr.54 = DEFAULT_VLAN
                ifType.54 = 53
                """),
            ("show system fans", " Fan Information\n  Num | State         | Failures\n -----+---------------+----------\n Sys-1 | Fan OK        | 0\n Sys-2 | Fan Failed    | 1\n"));
        Assert.Equal(new SshFacts("procurve", "HPE 2530-24G", "ArubaOS-Switch YA.16.11.0010", "CN00000000"), r.Facts);
        Assert.Equal(("sw-lager", "IT", null, 45L * 86400), (r.System.Name, r.System.Contact, r.System.Location, r.System.UptimeSeconds));
        Assert.True(Port(r, "1") is { Alias: "Drucker", Status: "up", Speed: 1_000_000_000, Mac: "02:00:5E:10:00:61", InBytes: 34714818, OutBytes: 44714818, InErrors: 2, OutDiscards: 5 });
        Assert.True(Port(r, "2") is { Alias: null, Enabled: false, Status: "down" });
        Assert.Equal(53, Port(r, "DEFAULT_VLAN").Type);
        Assert.True(r.Load is { Cpu: 7, MemoryUsed: 40_000_000, MemoryTotal: 100_000_000 });
        Assert.Equal(["fan Lüfter Sys-1 ok", "fan Lüfter Sys-2 bad"], Parts(r));
    }

    [Fact]
    public void ProCurve_operator_sees_ports_without_traffic()
    {
        var r = Read("procurve", "Invalid input: walkMIB", ("show version", ProCurveVersion), ("show system", ProCurveSystem),
            ("show interfaces brief", """
                 Status and Counters - Port Status

                                          | Intrusion                           MDI  Flow Bcast
                  Port         Type       | Alert     Enabled Status Mode       Mode Ctrl Limit
                  ------------ ---------- + --------- ------- ------ ---------- ---- ---- -----
                  1            100/1000T  | No        Yes     Up     1000FDx    MDIX off  0    
                  2            100/1000T  | No        No      Down   1000FDx    Auto off  0    
                """),
            ("show name", " Port Names\n\n  Port   Type      Name                                                            \n  ------ --------- ---------------------\n  1      100/1000T Drucker                                                   \n  2      100/1000T                                          \n"));
        Assert.True(Port(r, "1") is { Alias: "Drucker" or null, Status: "up", Enabled: true, Speed: 1_000_000_000, InBytes: null, FullDuplex: true });
        Assert.True(Port(r, "2") is { Enabled: false, Status: "down", Speed: 0 });
    }

    [Theory]
    [InlineData("""
                 Rx
                         100 total packets                    5000 total bytes
                          50 unicast packets
                           3 errors                              4 dropped
                           0 CRC/FCS
                 Tx
                         200 total packets                    6000 total bytes
                           5 errors                              6 dropped
        """)]
    [InlineData("""
                 Rate             RX                   TX        Total (RX+TX)
                 ---------------- -------------------- -------------------- --------------------
                 Mbits / sec                      0.00                 0.00                 0.00
                 Statistic        RX                   TX                   Total
                 ---------------- -------------------- -------------------- --------------------
                 Packets                           100                  200                  300
                 Bytes                            5000                 6000                11000
                 Jumbos                              0                    0                    0
                 Dropped                             4                    6                   10
                 Errors                              3                    5                    8
                  CRC/FCS                            0                  n/a                    0
        """)]
    public void Aruba_cx_old_and_new(string counters)
    {
        var r = Read("aoscx", "Invalid input: show",
            ("show version", "-----------------------------------------------------------------------------\nArubaOS-CX\n(c) Copyright 2017-2022 Hewlett Packard Enterprise Development LP\n-----------------------------------------------------------------------------\nVersion      : FL.10.09.1000\nBuild Date   : 2022-01-01\n"),
            ("show system", """
                Hostname              : cx1
                System Description    : FL.10.09.1000
                System Contact        : 
                System Location       : Rechenzentrum

                Vendor                : Aruba
                Product Name          : JL668A 6300F 24-port 1GbE and 4-port SFP56 Switch
                Chassis Serial Nbr    : SG00000000
                Base MAC Address      : 02005e-100070
                ArubaOS-CX Version    : FL.10.09.1000

                Time Zone             : UTC

                Up Time               : 1 week, 2 days, 3 hours, 4 minutes
                CPU Util (%)          : 7
                Memory Usage (%)      : 24
                """),
            ("show interface", $"""

                Interface 1/1/1 is up 
                 Admin state is up
                 Link state: up for 2 days (since Mon Jan 01 00:00:00 UTC 2026)
                 Link transitions: 1
                 Description: Uplink
                 Hardware: Ethernet, MAC Address: 02:00:5e:10:00:71 
                 MTU 1500 
                 Type 1GbT
                 Full-duplex 
                 qos trust none
                 Speed 1000 Mb/s 
                 Auto-negotiation is on
                {counters}
                Interface 1/1/2 is down (Administratively down) 
                 Admin state is down
                 State information: Administratively down
                 Hardware: Ethernet, MAC Address: 02:00:5e:10:00:72 
                """),
            ("show environment temperature", "Mbr/Slot-Sensor   Module Type        temperature  Status        \n1/1-PHY-01-08     line-card-module   46.00 C      normal        \n1/1-CPU           management-module  52.13 C      normal\n"),
            ("show environment power-supply", "Mbr/PSU  Number  Number          Type  Range  Status\n1/1      JL085A  CN00000000  ok    AC   100V-240V     Input fault     0  250\n1/2      N/A     N/A   --  --  Absent  0  0\n"));
        Assert.Equal(new SshFacts("aoscx", "JL668A 6300F 24-port 1GbE and 4-port SFP56 Switch", "AOS-CX FL.10.09.1000", "SG00000000"), r.Facts);
        Assert.Equal(("cx1", null, "Rechenzentrum", 9L * 86400 + 3 * 3600 + 240), (r.System.Name, r.System.Contact, r.System.Location, r.System.UptimeSeconds));
        Assert.True(Port(r, "1/1/1") is { Alias: "Uplink", Status: "up", Speed: 1_000_000_000, Mac: "02:00:5E:10:00:71", InBytes: 5000, OutBytes: 6000, InErrors: 3, OutErrors: 5, InDiscards: 4, OutDiscards: 6 });
        Assert.True(Port(r, "1/1/2") is { Enabled: false, Status: "down" });
        // Der Speicher kommt nur in Prozent, ohne Größe zeigt Bastion ihn nicht.
        Assert.True(r.Load is { Cpu: 7, MemoryTotal: null, Temperature: 52.13 });
    }

    [Fact]
    public void Comware()
    {
        var r = Read("comware", " % Unrecognized command found at '^' position.",
            ("display version", "HPE Comware Software, Version 7.1.070, Release 3506P02\nCopyright (c) 2010-2020 Hewlett Packard Enterprise Development LP\nHPE 5130-24G-4SFP+ EI Switch uptime is 0 weeks, 1 day, 2 hours, 3 minutes\nLast reboot reason : Power on\n"),
            ("display current-configuration | include sysname", " sysname sw-etage1"),
            ("display device manuinfo", " Slot 1 CPU 0:\n DEVICE_NAME          : 5130-24G-4SFP+ EI\n DEVICE_SERIAL_NUMBER : CN00000AAA\n MAC_ADDRESS          : 0200-5E10-0080\n"),
            ("display interface", """
                GigabitEthernet1/0/1
                Current state: UP
                Line protocol state: UP
                IP packet frame type: Ethernet II, hardware address: 0200-5e10-0081
                Description: Kamera
                Bandwidth: 1000000 kbps
                1000Mbps-speed mode, full-duplex mode
                Link speed type is autonegotiation, link duplex type is autonegotiation
                Peak input rate: 0 bytes/sec, at 00-00-00 00:00:00
                Last 300 seconds input: 5 packets/sec 600 bytes/sec 0%
                Input (total):  100 packets, 5000 bytes
                	90 unicasts, 5 broadcasts, 5 multicasts, 0 pauses
                Input (normal):  100 packets, - bytes
                	90 unicasts, 5 broadcasts, 5 multicasts, 0 pauses
                Input:  3 input errors, 0 runts, 0 giants, 0 throttles
                	0 CRC, 0 frame, - overruns, 0 aborts
                Output (total): 200 packets, 6000 bytes
                Output: 4 output errors, - underruns, - buffer failures

                GigabitEthernet1/0/2
                Current state: DOWN ( Administratively )
                Line protocol state: DOWN
                Description: GigabitEthernet1/0/2 Interface
                Unknown-speed mode, unknown-duplex mode

                Vlan-interface1
                Current state: UP
                Line protocol state: UP
                Input:  10 packets, 111 bytes, 2 drops
                Output:  10 packets, 222 bytes, 3 drops
                """),
            ("display cpu-usage", "Slot 1 CPU 0 CPU usage:\n       6% in last 5 seconds\n       7% in last 1 minute\n       8% in last 5 minutes\n"),
            ("display memory", "Memory statistics are measured in KB:\nSlot 1:\n             Total      Used      Free    Shared   Buffers    Cached   FreeRatio\nMem:        987904    400000    587904         0      1000    100000       59.5%\n"),
            ("display environment", " System temperature information (degree centigrade):\n Slot  Sensor    Temperature  LowerLimit  WarningUpperLimit\n 1     hotspot 1 38           0           60\n"),
            ("display fan", " Slot 1:\n Fan 1:\n State    : Normal\n Airflow Direction: Port-to-power\n Fan 2:\n State    : Fault\n"),
            ("display power", " Slot 1:\n PowerID State    Mode   Current(A)  Voltage(V)  Power(W)\n 1       Normal   AC     --          --          --\n 2       Absent   --     --          --          --\n"));
        Assert.Equal(new SshFacts("comware", "HPE 5130-24G-4SFP+ EI Switch", "Comware 7.1.070, Release 3506P02", "CN00000AAA"), r.Facts);
        Assert.Equal(("sw-etage1", 86400L + 2 * 3600 + 180), (r.System.Name, r.System.UptimeSeconds));
        Assert.True(Port(r, "GigabitEthernet1/0/1") is { Alias: "Kamera", Status: "up", Speed: 1_000_000_000, InBytes: 5000, OutBytes: 6000, InErrors: 3, OutErrors: 4, Mac: "02:00:5E:10:00:81", FullDuplex: true });
        Assert.True(Port(r, "GigabitEthernet1/0/2") is { Alias: null, Enabled: false, Status: "down" });
        Assert.True(Port(r, "Vlan-interface1") is { Type: 135, InBytes: 111, OutBytes: 222, InDiscards: 2, OutDiscards: 3 });
        Assert.True(r.Load is { Cpu: 7, MemoryUsed: 400000 * 1024, MemoryTotal: 987904L * 1024, Temperature: 38 });
        Assert.Equal(["fan Lüfter 1 ok", "fan Lüfter 2 bad", "power Netzteil 1 ok"], Parts(r));
    }

    [Fact]
    public void Huawei()
    {
        var r = Read("vrp", "Error: Unrecognized command found at '^' position.",
            ("display version", "Huawei Versatile Routing Platform Software\nVRP (R) software, Version 5.170 (S5720 V200R011C10SPC600)\nCopyright (C) 2000-2018 HUAWEI TECH CO., LTD\nHUAWEI S5720-28X-LI-AC Routing Switch uptime is 3 weeks, 2 days, 1 hour, 4 minutes\n"),
            ("display current-configuration | include sysname", "sysname hw1"),
            ("display esn", "ESN of slot 0: 2100000000AAAAAAAAAA"),
            ("display interface", """
                GigabitEthernet0/0/1 current state : UP
                Line protocol current state : UP
                Description:HUAWEI, Quidway Series, GigabitEthernet0/0/1 Interface
                Switch Port, Link-type : trunk(configured),
                PVID :    1, TPID : 8100(Hex), The Maximum Frame Length is 9216
                IP Sending Frames' Format is PKTFMT_ETHNT_2, Hardware address is 0200-5e10-0091
                Last physical up time   : 2026-01-01 00:00:00 UTC+01:00
                Current system time: 2026-01-05 10:00:00+01:00
                Port Mode: COMMON COPPER
                Speed : 1000,  Loopback: NONE
                Duplex: FULL,  Negotiation: ENABLE
                Mdi   : AUTO,  Flow-control: DISABLE
                Last 300 seconds input rate 600 bits/sec, 0 packets/sec
                Input peak rate 1000 bits/sec, Record time: 2026-01-01 00:00:00
                Input:  100 packets, 5000 bytes
                  Unicast:                 90,  Multicast:                 5
                  Discard:                  2,  Pause:                     0
                  Total Error:              3
                  CRC:                      0,  Giants:                    0
                Output:  200 packets, 6000 bytes
                  Unicast:                 90,  Multicast:                 5
                  Discard:                  4,  Pause:                     0
                  Total Error:              5
                GigabitEthernet0/0/2 current state : Administratively DOWN
                Line protocol current state : DOWN
                Description:Reserve
                """),
            ("display cpu-usage", "CPU Usage Stat. Cycle: 60 (Second)\nCPU Usage            : 12% Max: 90%\nCPU utilization for five seconds: 13%: one minute: 11%: five minutes: 10%\n"),
            ("display memory-usage", " Memory utilization statistics at 2026-01-05 10:00:00+01:00\n System Total Memory Is: 500000000 bytes\n Total Memory Used Is: 200000000 bytes\n Memory Using Percentage Is: 40%\n"));
        Assert.Equal(new SshFacts("vrp", "Huawei S5720-28X-LI-AC", "Huawei VRP S5720 V200R011C10SPC600", "2100000000AAAAAAAAAA"), r.Facts);
        Assert.Equal(("hw1", 23L * 86400 + 3600 + 240), (r.System.Name, r.System.UptimeSeconds));
        Assert.True(Port(r, "GigabitEthernet0/0/1") is { Alias: null, Status: "up", Speed: 1_000_000_000, InBytes: 5000, OutBytes: 6000, InErrors: 3, OutErrors: 5, InDiscards: 2, OutDiscards: 4, Mac: "02:00:5E:10:00:91", FullDuplex: true });
        Assert.True(Port(r, "GigabitEthernet0/0/2") is { Alias: "Reserve", Enabled: false });
        Assert.True(r.Load is { MemoryUsed: 200_000_000, MemoryTotal: 500_000_000, Cpu: 11 or 12 });
    }

    [Fact]
    public void Juniper()
    {
        var r = Read("junos", "error: syntax error: show",
            ("show version | no-more", "Hostname: ex1\nModel: ex3400-24t\nJunos: 21.4R3.15\nJUNOS OS Kernel 32-bit  [20220101.000000_builder_stable_12]\n"),
            ("show interfaces extensive | no-more", """
                Physical interface: ge-0/0/0, Enabled, Physical link is Up
                  Interface index: 650, SNMP ifIndex: 513, Generation: 153
                  Description: Zum Router
                  Link-level type: Ethernet, MTU: 1514, LAN-PHY mode, Speed: Auto, Duplex: Auto, BPDU Error: None,
                  Current address: 02:00:5e:10:00:a1, Hardware address: 02:00:5e:10:00:a1
                  Traffic statistics:
                   Input  bytes  :                 5000                  500 bps
                   Output bytes  :                 6000                  600 bps
                   Input  packets:                   10                    0 pps
                  Input errors:
                    Errors: 1, Drops: 2, Framing errors: 0, Runts: 0, Policed discards: 0
                  Output errors:
                    Carrier transitions: 5, Errors: 3, Drops: 4, Collisions: 0, Aged packets: 0
                  Autonegotiation information:
                    Negotiation status: Complete
                    Link partner:
                        Link mode: Full-duplex, Flow control: None, Remote fault: OK, Link partner Speed: 1000 Mbps
                  Logical interface ge-0/0/0.0 (Index 550) (SNMP ifIndex 514) (Generation 159)
                    Traffic statistics:
                     Input  bytes  :                    1
                     Output bytes  :                    2

                Physical interface: ge-0/0/1, Administratively down, Physical link is Down
                  Link-level type: Ethernet, MTU: 1514, Speed: Auto

                Physical interface: ae0, Enabled, Physical link is Down

                Physical interface: gre, Enabled, Physical link is Up
                Physical interface: pfe-0/0/0, Enabled, Physical link is Up
                Physical interface: lsi, Enabled, Physical link is Up
                Physical interface: lo0, Enabled, Physical link is Up
                """),
            ("show chassis routing-engine | no-more", "Routing Engine status:\n  Slot 0:\n    Temperature                 40 degrees C / 104 degrees F\n    CPU temperature             45 degrees C / 113 degrees F\n    DRAM                      2048 MB\n    Memory utilization          50 percent\n    CPU utilization:\n      User                       5 percent\n      Idle                      88 percent\n"),
            ("show chassis environment | no-more", """
                Class Item                           Status     Measurement
                Power FPC 0 Power Supply 0           OK         
                      FPC 0 Power Supply 1           Absent
                Temp  FPC 0 CPU                      OK         47 degrees C / 116 degrees F
                Fans  FPC 0 Fan 1                    OK         Spinning at normal speed
                      FPC 0 Fan 2                    Failed     
                """),
            ("show chassis hardware | match Chassis", "Chassis                                NX0000000000      EX3400-24T"),
            ("show system uptime | no-more", "Current time: 2026-01-05 09:00:00 UTC\nSystem booted: 2025-12-01 05:39:00 UTC (5w0d 03:21 ago)\nProtocols started: 2025-12-01 05:41:00 UTC (5w0d 03:19 ago)\n"));
        Assert.Equal(new SshFacts("junos", "Juniper ex3400-24t", "Junos 21.4R3.15", "NX0000000000"), r.Facts);
        Assert.Equal(("ex1", 5L * 604800 + 3 * 3600 + 21 * 60), (r.System.Name, r.System.UptimeSeconds));
        Assert.Equal(["ge-0/0/0", "ge-0/0/1", "ae0", "lo0"], r.Interfaces!.Select(p => p.Name));
        Assert.True(Port(r, "ge-0/0/0") is { Alias: "Zum Router", Status: "up", Speed: 1_000_000_000, InBytes: 5000, OutBytes: 6000, InErrors: 1, InDiscards: 2, OutErrors: 3, OutDiscards: 4, Mac: "02:00:5E:10:00:A1" });
        Assert.True(Port(r, "ge-0/0/1") is { Enabled: false, Status: "down" });
        Assert.True(Port(r, "ae0") is { Enabled: true, Status: "down", Type: 161 });
        Assert.True(r.Load is { Cpu: 12, MemoryUsed: 1L << 30, MemoryTotal: 2L << 30, Temperature: 47 });
        Assert.Equal(["fan FPC 0 Fan 1 ok", "fan FPC 0 Fan 2 bad", "power FPC 0 Power Supply 0 ok"], Parts(r));
    }

    [Fact]
    public void FortiGate()
    {
        var r = Read("fortios", "Unknown action 0\n\nCommand fail. Return code -1",
            ("get system status", "Version: FortiGate-60F v7.2.5,build1517,230606 (GA.F)\nVirus-DB: 1.00000(2018-04-09 18:07)\nSerial-Number: FGT60F0000000000\nBIOS version: 05000010\nHostname: fw-zentrale\nOperation Mode: NAT\n"),
            ("get system performance status", "CPU states: 1% user 2% system 0% nice 97% idle 0% iowait 0% irq 0% softirq\nCPU0 states: 3% user 0% system 0% nice 97% idle\nMemory: 1900000k total, 900000k used (47.4%), 700000k free (36.8%), 300000k freeable (15.8%)\nUptime: 10 days,  3 hours,  40 minutes\n"),
            ("get system interface physical", """
                == [onboard]
                	==[wan1]
                		mode: static
                		ip: 192.0.2.1 255.255.255.0
                		ipv6: ::/0
                		status: up
                		speed: 1000Mbps (Duplex: full)
                	==[internal1]
                		mode: static
                		ip: 0.0.0.0 0.0.0.0
                		status: down
                		speed: n/a
                """),
            ("show system interface | grep -E \"edit |set alias\"", "    edit \"wan1\"\n        set alias \"Internet\"\n    edit \"internal1\"\n    edit \"ha1\"\n"),
            ("diagnose netlink interface list", """
                if=lo family=00 type=772 index=1 mtu=16436 link=0 master=0
                ref=5 state=start present fw_flags=0 flags=up loopback run 
                stat: rxp=9 txp=9 rxb=99 txb=99 rxe=0 txe=0 rxd=0 txd=0 mc=0 collision=0
                if=wan1 family=00 type=1 index=3 mtu=1500 link=0 master=0
                ref=27 state=start present fw_flags=0 flags=up broadcast run multicast 
                Qdisc=mq hw_addr=02:00:5e:10:00:b1 broadcast_addr=ff:ff:ff:ff:ff:ff
                stat: rxp=61149 txp=81109 rxb=5839308 txb=52396373 rxe=1 txe=2 rxd=3 txd=4 mc=95 collision=0 @ time=1678486883
                if=internal1 family=00 type=1 index=4 mtu=1500 link=0 master=0
                ref=27 state=start present no_carrier fw_flags=0 flags=up broadcast multicast 
                Qdisc=mq hw_addr=02:00:5e:10:00:b2 broadcast_addr=ff:ff:ff:ff:ff:ff
                stat: rxp=0 txp=0 rxb=0 txb=0 rxe=0 txe=0 rxd=0 txd=0 mc=0 collision=0 @ time=1678486883
                if=ssl.root family=00 type=65534 index=9 mtu=1500 link=0 master=0
                flags=up p2p run noarp multicast 
                stat: rxp=0 txp=0 rxb=0 txb=0 rxe=0 txe=0 rxd=0 txd=0 mc=0 collision=0 @ time=1678486883
                """),
            ("execute sensor list", " 1 +3.3V              alarm=0  value=3.3  threshold_status=0\n 2 DTS CPU            alarm=0  value=51  threshold_status=0\n 3 FAN1               alarm=0  value=4800  threshold_status=0\n 4 PS2 Status         alarm=1\n"));
        Assert.Equal(new SshFacts("fortios", "FortiGate 60F", "FortiOS 7.2.5", "FGT60F0000000000"), r.Facts);
        Assert.Equal(("fw-zentrale", 10L * 86400 + 3 * 3600 + 2400), (r.System.Name, r.System.UptimeSeconds));
        Assert.Equal(["wan1", "internal1"], r.Interfaces!.Select(p => p.Name));
        Assert.True(Port(r, "wan1") is { Alias: "Internet", Status: "up", Enabled: true, Speed: 1_000_000_000, Mac: "02:00:5E:10:00:B1", InBytes: 5839308, OutBytes: 52396373, InErrors: 1, OutErrors: 2, InDiscards: 3, OutDiscards: 4, FullDuplex: true });
        Assert.True(Port(r, "internal1") is { Alias: null, Status: "down", Speed: 0 });
        Assert.True(r.Load is { Cpu: 3, MemoryUsed: 900000L * 1024, MemoryTotal: 1900000L * 1024, Temperature: 51 });
        Assert.Contains("fan FAN1 ok", Parts(r));
    }

    [Fact]
    public void Every_step_only_reads()
    {
        string[] reading = ["show ", "display ", "get ", "walkMIB ", "diagnose netlink interface list", "execute sensor list", "/bin/sh -c "];
        // Blättern ausschalten gilt nur für diese Anmeldung, „config global“ wählt nur den Bereich.
        string[] session = ["terminal length 0", "terminal pager 0", "terminal datadump", "no page", "screen-length disable", "screen-length 0 temporary", "set cli screen-length 0", "config global"];
        // RouterOS liest mit einem kleinen Skript, darin stehen nur Abfragen.
        Assert.All(SshSystems.All.OfType<Bastion.Server.NetworkDevices.MikroTik.RouterOsSystem>().Single().Steps, s => Assert.DoesNotMatch(@"\] ?(add|set|remove|enable|disable|move)\b|/[a-z0-9 -]* (add|set|remove|enable|disable|move|unset|reset|run|import|export|save|load|install|reboot|fetch)\b", s.Text));
        Assert.All(SshSystems.All.Where(s => s is not Bastion.Server.NetworkDevices.MikroTik.RouterOsSystem).SelectMany(s => s.Steps), s => Assert.True(session.Contains(s.Text) || reading.Any(r => s.Text.StartsWith(r, StringComparison.Ordinal)), s.Text));
        Assert.All(SshSystems.All, s => Assert.InRange(s.Steps.Count, 1, SshSteps.MaxSteps));
        Assert.Equal(SshSystems.All.Count, SshSystems.All.Select(s => s.Key).Distinct().Count());
        Assert.All(SshSystems.All, s => Assert.InRange(s.Key.Length, 1, 32));
    }

    [Fact]
    public void Nothing_is_guessed_from_an_unknown_device()
    {
        Assert.DoesNotContain(SshSystems.All, s => s.Recognizes("Welcome\n% Unknown command\nError: unknown"));
        Assert.All(SshSystems.All, s => Assert.Null(s.Read([], At)));
        Assert.All(SshSystems.All, s => Assert.Null(s.Read([.. s.Steps.Select(_ => new SshStepResult("% Invalid input"))], At)));
    }
}
