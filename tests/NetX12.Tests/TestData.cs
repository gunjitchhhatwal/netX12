using NetX12.Syntax;

namespace NetX12.Tests;

internal static class TestData
{
    public static X12Delimiters Delimiters => new('*', ':', '~', '^');

    public const string ValidInterchange =
        "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
        "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
        "ST*999*0001~" +
        "N1*ST*ACME~" +
        "SE*3*0001~" +
        "GE*1*1~" +
        "IEA*1*000000001~";
}
