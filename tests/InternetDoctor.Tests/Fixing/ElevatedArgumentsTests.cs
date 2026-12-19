using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using InternetDoctor.Fixing;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public class ElevatedArgumentsTests
    {
        const string Id = "0123456789abcdef0123456789abcdef";

        /// <summary>윈도우가 새 프로세스의 명령줄을 나누는 방법 그대로 나눈다.</summary>
        internal static string[] Split(string arguments)
        {
            IntPtr list = CommandLineToArgvW("InternetDoctor.exe " + arguments, out int count);
            if (list == IntPtr.Zero) throw new Win32Exception();
            try { return Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size))!).ToArray(); }
            finally { LocalFree(list); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);

        [Theory]
        [InlineData("dns|{00000000-0000-0000-0000-0000000000AA}|google")]
        [InlineData("dnsset|{00000000-0000-0000-0000-0000000000AA}|dhcp|dhcp")]
        [InlineData("dnsset|{00000000-0000-0000-0000-0000000000AA}|192.0.2.1,192.0.2.2|2001:db8::1,fe80::1%12")]
        [InlineData("autotuning|normal")]
        [InlineData("sharing|0")]
        [InlineData("proxy|1")]
        [InlineData("app-usage")]
        [InlineData("")]
        [InlineData("two words\tand tab")]
        [InlineData("quote \" inside")]
        [InlineData("\"")]
        [InlineData("ends with slash\\")]
        [InlineData("a\\\\\"b c\\\\")]
        [InlineData("back\\slash \\\\server\\share")]
        public void Arguments_survive_the_windows_command_line(string op)
        {
            var sent = new ElevatedArguments(Id, true, new[] { op, "sharing|3" });
            var args = Split(sent.ToCommandLine());
            Assert.Equal(new[] { "--elevated", Id, "1", op, "sharing|3" }, args);
            var parsed = ElevatedArguments.TryParse(args);
            Assert.NotNull(parsed);
            Assert.Equal((Id, true), (parsed!.Pipe, parsed.WasOnline));
            Assert.Equal(sent.Ops, parsed.Ops);
        }

        [Fact]
        public void Offline_is_passed_as_zero() =>
            Assert.False(ElevatedArguments.TryParse(Split(new ElevatedArguments(Id, false, new[] { "sharing|0" }).ToCommandLine()))!.WasOnline);

        /// <summary>0 문자 뒤는 윈도우가 잘라 버려 다른 작업이 될 수 있다.</summary>
        [Fact]
        public void Null_character_is_refused() =>
            Assert.Throws<ArgumentException>(() => new ElevatedArguments(Id, true, new[] { "sharing|0\0|1" }).ToCommandLine());

        [Theory]
        [InlineData]
        [InlineData("--elevated")]
        [InlineData("--elevated", Id)]
        [InlineData("--elevated", Id, "1")]
        [InlineData("--ELEVATED", Id, "1", "sharing|0")]
        [InlineData("elevated", Id, "1", "sharing|0")]
        [InlineData("--elevated", "0123456789ABCDEF0123456789ABCDEF", "1", "sharing|0")]
        [InlineData("--elevated", " " + Id, "1", "sharing|0")]
        [InlineData("--elevated", "01234567-89ab-cdef-0123-456789abcdef", "1", "sharing|0")]
        [InlineData("--elevated", "..\\other", "1", "sharing|0")]
        [InlineData("--elevated", Id, "2", "sharing|0")]
        [InlineData("--elevated", Id, "true", "sharing|0")]
        [InlineData("--elevated", Id, "", "sharing|0")]
        [InlineData("--elevated", Id, "sharing|0", "1")]
        public void Malformed_arguments_are_refused(params string[] args) => Assert.Null(ElevatedArguments.TryParse(args));
    }
}
