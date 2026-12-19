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
        static readonly UndoEntry Proxy = new UndoEntry(ProblemId.Proxy, "proxy|1", "proxy|0", At, true);
        static readonly UndoEntry Tuning = new UndoEntry(ProblemId.AutoTuning, "autotuning|disabled", "autotuning|normal", At, true);
        static readonly UndoEntry Sharing = new UndoEntry(ProblemId.UpdateSharing, "sharing|3", "sharing|0", At, true);

        static UndoEntry Dns(string id, string restore, string applied) =>
            new UndoEntry(ProblemId.Dns, "dnsset|" + id + "|" + restore, "dnsset|" + id + "|" + applied, At, true);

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
            var entries = new[] { Dns(Id, "dhcp|fe80::1%12", "1.1.1.1,1.0.0.1|dhcp"), Proxy with { Confirmed = false }, Tuning, Sharing };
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
        [InlineData("{}")]
        [InlineData("{\"a\":[]}")]
        [InlineData("\"x\"")]
        [InlineData("[1]")]
        [InlineData("[{}]")]
        [InlineData("[{\"Id\":\"Proxy\",\"RestoreOp\":\"proxy|1\",")]
        public void Damaged_file_loads_as_Damaged_and_is_not_deleted(string text)
        {
            WriteRaw(text);
            var load = Store.Load();
            Assert.True(load.Damaged);
            Assert.False(load.Unreadable);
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
        public void Entry_without_Confirmed_is_unconfirmed()
        {
            Store.Save(new[] { Proxy });
            string text = File.ReadAllText(UndoFile);
            Assert.Contains(",\"Confirmed\":true", text);
            WriteRaw(text.Replace(",\"Confirmed\":true", ""));
            Assert.Equal(new[] { Proxy with { Confirmed = false } }, Store.Load().Entries);
            Assert.False(Store.Load().Damaged);
        }

        [Fact]
        public void File_that_cannot_be_opened_is_never_overwritten()
        {
            Store.Save(new[] { Proxy });
            using (new FileStream(UndoFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var load = Store.Load();
                Assert.True(load.Unreadable);
                Assert.False(load.Damaged);
                Assert.Empty(load.Entries);
                Assert.Throws<IOException>(() => Store.Save(new[] { Tuning }));
            }
            Assert.Equal(new[] { "undo.json" }, Directory.GetFiles(Folder).Select(Path.GetFileName));
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
        }

        static readonly UndoEntry ProxyAt = Proxy with { ProxyServer = "http=127.0.0.1:9;https=127.0.0.1:9" };

        [Fact]
        public void Proxy_address_survives_reload_and_old_rows_have_none()
        {
            Store.Save(new[] { ProxyAt, Tuning });
            Assert.Equal(new[] { ProxyAt, Tuning }, Store.Load().Entries);
            Store.Save(new[] { Proxy });
            Assert.DoesNotContain("ProxyServer", File.ReadAllText(UndoFile)); // 예전 파일과 같은 모양
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
        }

        [Theory]
        [InlineData("a\\u0000b")]
        [InlineData("a\\nb")]
        [InlineData("a\\u0085b")]
        [InlineData(null)] // 너무 긴 글자
        public void Bad_proxy_address_makes_only_its_row_damaged(string? json)
        {
            Store.Save(new[] { Proxy with { ProxyServer = "ADDRESS" }, Tuning });
            string text = File.ReadAllText(UndoFile);
            Assert.Contains("ADDRESS", text);
            WriteRaw(text.Replace("ADDRESS", json ?? new string('a', 2049)));
            var load = Store.Load();
            Assert.True(load.Damaged);
            Assert.Equal(new[] { Tuning }, load.Entries);
        }

        [Fact]
        public void Bad_proxy_address_is_not_saved()
        {
            Assert.Throws<ArgumentException>(() => Store.Save(new[] { Proxy with { ProxyServer = "a\nb" } }));
            Assert.Throws<ArgumentException>(() => Store.Save(new[] { Tuning with { ProxyServer = "a" } })); // 프록시의 것이 아니다
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Proxy_with_another_address_is_ChangedElsewhere(bool confirmed)
        {
            var entry = ProxyAt with { Confirmed = confirmed };
            var s = new FakeSettings { ProxyServer = ProxyAt.ProxyServer! };
            Assert.Equal(UndoCheck.Ready, UndoStore.Check(entry, s));
            s.ProxyServer = "127.0.0.1:8080";
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(entry, s));
            Assert.Equal(UndoCheck.Ready, UndoStore.Check(entry with { ProxyServer = null }, s)); // 예전 파일
        }

        [Fact]
        public void Merge_keeps_the_proxy_address_with_its_original()
        {
            var added = Proxy with { ProxyServer = "127.0.0.1:8080", Confirmed = false };
            Assert.Equal(new[] { added }, UndoStore.Merge(new[] { ProxyAt }, new[] { added }));
            Assert.Equal(new[] { added with { ProxyServer = ProxyAt.ProxyServer } }, UndoStore.Merge(new[] { ProxyAt with { Confirmed = false } }, new[] { added }));
            Assert.Equal(new[] { added with { ProxyServer = null } }, UndoStore.Merge(new[] { Proxy with { Confirmed = false } }, new[] { added }));
        }

        string TempFile => Path.Combine(Folder, "undo.json.tmp");

        [Fact]
        public void Complete_temp_file_is_used_when_the_replace_was_cut_off()
        {
            Store.Save(new[] { Proxy, Tuning });
            File.Move(UndoFile, TempFile);
            var load = Store.Load();
            Assert.Equal(new[] { Proxy, Tuning }, load.Entries);
            Assert.False(load.Damaged);
            Assert.False(load.Unreadable);
            Assert.False(File.Exists(UndoFile)); // 읽기는 파일을 바꾸지 않는다

            Store.Save(new[] { Tuning });
            Assert.Equal(new[] { Tuning }, Store.Load().Entries);
            Assert.Equal(new[] { "undo.json" }, Directory.GetFiles(Folder).Select(Path.GetFileName));
        }

        [Theory]
        [InlineData("")]
        [InlineData("[{\"Id\":\"Proxy\",\"RestoreOp\":\"proxy|1\",")]
        [InlineData("[{\"Id\":\"Proxy\"}]")]
        public void Incomplete_temp_file_is_ignored(string text)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(TempFile, text);
            var load = Store.Load();
            Assert.Empty(load.Entries);
            Assert.False(load.Damaged);
            Assert.False(load.Unreadable);
            Store.Save(new[] { Proxy });
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
        }

        [Fact]
        public void Temp_file_that_cannot_be_opened_is_not_taken_for_an_empty_one()
        {
            Store.Save(new[] { Proxy });
            File.Move(UndoFile, TempFile);
            using (new FileStream(TempFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.True(Store.Load().Unreadable);
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
        }

        [Fact]
        public void Temp_file_is_ignored_while_the_real_file_exists()
        {
            Store.Save(new[] { Tuning });
            File.Copy(UndoFile, TempFile);
            Store.Save(new[] { Proxy });
            File.WriteAllText(TempFile, "[]");
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
            WriteRaw("broken");
            Assert.True(Store.Load().Damaged);
        }

        [Fact]
        public void Entries_that_could_not_be_loaded_again_are_refused_and_the_file_stays()
        {
            Store.Save(new[] { Proxy });
            Assert.Throws<ArgumentException>(() => Store.Save(new[] { Proxy with { RestoreOp = "rm|x" } }));
            Assert.Equal(new[] { Proxy }, Store.Load().Entries);
        }

        static readonly UndoEntry ToGoogle = Dns(Id.ToLowerInvariant(), "1.1.1.1,1.0.0.1|dhcp", "8.8.8.8,8.8.4.4|dhcp") with { At = At.AddDays(1), Confirmed = false };

        [Fact]
        public void Second_fix_keeps_first_original() =>
            Assert.Equal(new[] { ToGoogle with { RestoreOp = ToCloudflare.RestoreOp }, Proxy },
                UndoStore.Merge(new[] { ToCloudflare, Proxy }, new[] { ToGoogle }));

        [Fact]
        public void Second_fix_after_the_user_changed_the_setting_keeps_the_users_value()
        {
            var fromUser = ToGoogle with { RestoreOp = "dnsset|" + Id + "|192.0.2.7|dhcp" };
            Assert.Equal(new[] { fromUser }, UndoStore.Merge(new[] { ToCloudflare }, new[] { fromUser }));
        }

        [Fact]
        public void Second_fix_after_an_unconfirmed_one_keeps_the_first_original()
        {
            // 첫 변경이 절반만 된 상태에서 다시 고쳤다
            var fromHalf = ToGoogle with { RestoreOp = "dnsset|" + Id + "|1.1.1.1|dhcp" };
            Assert.Equal(new[] { fromHalf with { RestoreOp = ToCloudflare.RestoreOp } },
                UndoStore.Merge(new[] { ToCloudflare with { Confirmed = false } }, new[] { fromHalf }));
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
        public void Half_applied_dns_can_be_undone_only_when_unconfirmed()
        {
            // 첫 번째 서버만 들어가고 멈췄다
            var half = WithDns("1.1.1.1");
            Assert.Equal(UndoCheck.Ready, UndoStore.Check(ToCloudflare with { Confirmed = false }, half));
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(ToCloudflare, half));
        }

        [Fact]
        public void Unconfirmed_entry_follows_the_other_rules()
        {
            var entry = ToCloudflare with { Confirmed = false };
            var s = WithDns("1.1.1.1", "1.0.0.1");
            Assert.Equal(UndoCheck.Ready, UndoStore.Check(entry, s));
            s.Unreadable = true;
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(entry, s));
            Assert.Equal(UndoCheck.ChangedElsewhere, UndoStore.Check(entry, new FakeSettings())); // 이미 원래 값
            s.Dns.Clear();
            Assert.Equal(UndoCheck.AdapterMissing, UndoStore.Check(entry, s));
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
