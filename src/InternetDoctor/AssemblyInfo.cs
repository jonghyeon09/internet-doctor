using System.Runtime.InteropServices;

// 관리자 권한으로도 실행되므로 실행 파일 옆에 놓인 같은 이름의 DLL을 읽지 않게 한다. 쓰는 DLL은 모두 System32에 있다.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
