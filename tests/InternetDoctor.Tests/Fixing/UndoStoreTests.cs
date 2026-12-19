using System;
using System.IO;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public sealed class UndoStoreTests : IDisposable
    {
        const string Id = FakeSettings.Adapter, Other = FakeSettings.OtherAdapter;
        static readonly DateTime At = new DateTime(2026, 12, 19, 10, 20, 30, 456, DateTimeKind.Local).AddTicks(7);
        static readonly UndoEntry Proxy = new UndoEntry(ProblemId.Proxy, "proxy|1", "proxy|0", At);
        static readonly UndoEntry Tuning = new UndoEntry(ProblemId.AutoTuning, "autotuning|disabled", "autotuning|normal", At);
        static readonly UndoEntry Sharing = new UndoEntry(ProblemId.UpdateSharing, "sharing|3", "sharing|0", At);

        static UndoEntry Dns(string id, string restore, string applied) =>
            new UndoEntry(ProblemId.Dns, "dnsset|" + id + "|" + restore, "dnsset|" + id + "|" + applied, At);

        readonly string _root = Path.Combine(Path.GetTempPath(), "idt-undo-" + Guid.NewGuid().ToString("N"));
        string Folder => Path.Combine(_root, "InternetDoctor");
        string UndoFile => Path.Combine(Folder, "undo.json");
        UndoStore Store => new UndoStore(Folder);

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        void WriteRaw(string text)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(UndoFile, text);
        }

        [Fact]
        public void Undo_survives_reload()
        {
            var entries = new[] { Dns(Id, "dhcp|fe80::1%12", "1.1.1.1,1.0.0.1|dhcp"), Proxy, Tuning, Sharing };
            Store.Save(entries);
            var load = Store.Load();
            Assert.False(load.Damaged);
            Assert.Equal(entries, load.Entries);
            Assert.Equal(DateTimeKind.Local, load.Entries[0].At.Kind);
        }

        [Fact]
        public void Saving_again_replaces_the_file_and_leaves_nothing_else()
        {
            Store.Save(new[] { Proxy, Tuning });
            Store.Save(new[] { Tuning });
            Assert.Equal(new[] { Tuning }, Store.Load().Entries);
            Assert.Equal(new[] { "undo.json" }, Directory.GetFiles(Folder).Select(Path.GetFileName));
            Store.Save(new UndoEntry[0]);
            Assert.Empty(Store.Load().Entries);
            Assert.False(Store.Load().Damaged);
        }

        [Fact]
        public void Missing_file_is_empty_and_not_damaged()
        {
            var load = Store.Load();
            Assert.Empty(load.Entries);
            Assert.False(load.Damaged);
            Assert.False(Directory.Exists(Folder)); // 읽기만으로 폴더를 만들지 않는다
        }

        [Theory]
        [InlineData("")]
        [InlineData("\0\0\0\0\0\0\0\0")]
        [InlineData("null")]
        [InlineData("[null]")]
        [InlineData("[{}]")]
        [InlineData("[{\"Id\":\"Proxy\",\"RestoreOp\":\"proxy|1\",")]
        public void Damaged_file_loads_as_Damaged_and_is_not_deleted(string text)
        {
            WriteRaw(text);
            var load = Store.Load();
            Assert.True(load.Damaged);
            Assert.Empty(load.Entries);
            Assert.Equal(text, File.ReadAllText(UndoFile));
        }

        [Theory]
        [InlineData("proxy|1", "rm|x")]
        [InlineData("proxy|0", "rm|x")]
        [InlineData("\"Proxy\"", "\"Cable\"")]         // 고칠 수 없는 문제
        [InlineData("\"Proxy\"", "\"77\"")]
        [InlineData("proxy|1", "autotuning|disabled")] // 문제와 맞지 않는 작업
        public void Invalid_entry_makes_the_load_damaged_but_keeps_the_valid_ones(string valid, string changed)
        {
            Store.Save(new[] { Proxy, Tuning });
            string text = File.ReadAllText(UndoFile);
            Assert.Contains(valid, text);
            WriteRaw(text.Replace(valid, changed));
            var load = Store.Load();
            Assert.True(load.Damaged);
            Assert.Equal(new[] { Tuning }, load.Entries);
        }

        [Fact]
        public void Saving_over_a_damaged_file_keeps_every_damaged_one()
        {
            WriteRaw("broken 1");
            Store.Save(new[] { Proxy });
            Assert.Equal("broken 1", File.ReadAllText(Path.Combine(Folder, "undo.damaged.json")));
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
            Assert.False(Store.Load().Damaged);

            WriteRaw("broken 2");
            Store.Save(new[] { Tuning });
            Assert.Equal("broken 1", File.ReadAllText(Path.Combine(Folder, "undo.damaged.json")));
            Assert.Equal("broken 2", File.ReadAllText(Path.Combine(Folder, "undo.damaged.2.json")));
            Assert.Equal(new[] { Tuning }, Store.Load().Entries);
        }

        [Fact]
        public void Entries_that_could_not_be_loaded_again_are_refused_and_the_file_stays()
        {
            Store.Save(new[] { Proxy });
            Assert.Throws<ArgumentException>(() => Store.Save(new[] { Proxy with { RestoreOp = "rm|x" } }));
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
        }

        [Fact]
        public void Second_fix_keeps_first_original()
        {
            var first = Dns(Id, "dhcp|dhcp", "1.1.1.1,1.0.0.1|dhcp");
            var second = Dns(Id.ToLowerInvariant(), "1.1.1.1,1.0.0.1|dhcp", "8.8.8.8,8.8.4.4|dhcp") with { At = At.AddDays(1) };
            var merged = UndoStore.Merge(new[] { first, Proxy }, new[] { second });
            Assert.Equal(new[] { second with { RestoreOp = first.RestoreOp }, Proxy }, merged);
        }

        [Fact]
        public void Merge_adds_other_problems_and_other_adapters()
        {
            var first = Dns(Id, "dhcp|dhcp", "1.1.1.1,1.0.0.1|dhcp");
            var other = Dns(Other, "192.0.2.1|dhcp", "1.1.1.1,1.0.0.1|dhcp");
            Assert.Equal(new[] { first, other, Tuning }, UndoStore.Merge(new[] { first }, new[] { other, Tuning }));
            Assert.Equal(new[] { Proxy }, UndoStore.Merge(new UndoEntry[0], new[] { Proxy }));
        }

        static FakeSettings WithDns(params string[] manualV4)
        {
            var s = new FakeSettings();
            s.Dns[Id] = new DnsConfig(manualV4, new string[0], true, false, false);
            return s;
        }

        static readonly UndoEntry ToCloudflare = Dns(Id, "dhcp|dhcp", "1.1.1.1,1.0.0.1|dhcp");

        [Fact]
        public void Check_is_Ready_when_current_value_is_ours()
        {
            var s = WithDns("1.1.1.1", "1.0.0.1");
            s.SharingMode = 0;
            Assert.All(new[] { ToCloudflare, Proxy, Tuning, Sharing }, e => Assert.Equal(UndoCheck.Ready, UndoStore.Check(e, s)));
            Assert.Empty(s.Applied);
        }

        [Fact]
        public void Check_is_ChangedElsewhere_when_current_value_is_not_ours()
        {
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(ToCloudflare, WithDns("8.8.8.8", "8.8.4.4")));
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(ToCloudflare, WithDns("1.0.0.1", "1.1.1.1")));
            var s = new FakeSettings { AutoTuning = "restricted", SharingMode = 2 };
            Assert.All(new[] { Tuning, Sharing }, e => Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(e, s)));
        }

        [Fact]
        public void Check_is_ChangedElsewhere_when_already_back_to_the_original()
        {
            var s = new FakeSettings { ProxyEnabled = true, AutoTuning = "disabled", SharingMode = 3 };
            Assert.All(new[] { ToCloudflare, Proxy, Tuning, Sharing }, e => Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(e, s)));
            // 원래 값과 바꾼 값이 같으면 되돌릴 것이 없다
            var same = Dns(Id, "1.1.1.1|dhcp", "1.1.1.1|dhcp");
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(same, WithDns("1.1.1.1")));
        }

        [Fact]
        public void Check_is_AdapterMissing_when_adapter_gone()
        {
            var s = new FakeSettings { SharingMode = 0 };
            s.Dns.Clear();
            s.Dns[Other] = new DnsConfig(new[] { "1.1.1.1", "1.0.0.1" }, new string[0], true, false, false);
            Assert.Equal(UndoCheck.AdapterMissing, UndoStore.Check(ToCloudflare, s));
            Assert.Equal(UndoCheck.Ready, UndoStore.Check(Sharing, s));
        }

        [Fact]
        public void Check_is_ChangedElsewhere_when_the_value_cannot_be_read()
        {
            var s = WithDns("1.1.1.1", "1.0.0.1");
            s.SharingMode = 0;
            s.Unreadable = true;
            Assert.All(new[] { ToCloudflare, Proxy, Tuning, Sharing }, e => Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(e, s)));
        }
    }
}
