using System;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Errors;
using Xunit;

namespace LacertMCP.Tests.Bridge
{
    /// <summary>
    /// First live run (2026-12-07): the Lacerte SDK is a .NET assembly registered
    /// for COM, so a .NET caller can be handed managed objects whose classes are
    /// not public. These tests pin <see cref="SdkInvoke"/> against that shape:
    /// a public interface implemented by a non-public class, a <c>ref string</c>
    /// parameter, enum results and enum properties.
    /// </summary>
    public class SdkInvokeTests
    {
        public enum FakeTapiStatus { Success = 0, InvalidClient = 7 }
        public enum FakeTaxType { Individual = 0, Partnership = 1, Corporate = 2 }

        // Deliberately NOT in 0..4 order: the mapping must go by name.
        public enum FakeTpsdkStatus { ConsentDenied = 40, AccessGranted = 10, VersionBlocked = 20, NotSignedIn = 30, LacerteTaxSetupRequired = 50 }

        public interface IFakeReader
        {
            FakeTapiStatus ReadFromDBFData(int appId, string dataPath, string dbf, ref string xml);
            bool CanUseNewApis(int year, string module);
            FakeTapiStatus Typed(FakeTaxType type, string year);
            void Boom();
        }

        public interface IFakeClient
        {
            string ClientID { get; set; }
            FakeTaxType TaxType { get; set; }
        }

        // Private nested = inaccessible to a `dynamic` call site in another assembly.
        private sealed class HiddenReader : IFakeReader
        {
            public string? SeenModule;
            public FakeTaxType SeenType;
            public string? SeenYear;

            public FakeTapiStatus ReadFromDBFData(int appId, string dataPath, string dbf, ref string xml)
            {
                xml = "<rows app='" + appId + "' dbf='" + dbf + "'/>";
                return dataPath.Length == 0 ? FakeTapiStatus.InvalidClient : FakeTapiStatus.Success;
            }

            public bool CanUseNewApis(int year, string module) { SeenModule = module; return year >= 2021; }
            public FakeTapiStatus Typed(FakeTaxType type, string year) { SeenType = type; SeenYear = year; return FakeTapiStatus.Success; }
            public void Boom() => throw new InvalidOperationException("sdk said no");
        }

        private sealed class HiddenClient : IFakeClient
        {
            public string ClientID { get; set; } = "";
            public FakeTaxType TaxType { get; set; }
        }

        [Fact]
        public void CallRef_WritesRefStringBack_And_ReturnsEnumStatus()
        {
            var args = new object?[] { 12, @"C:\Lacerte\25tax\IDATA", "DATA1", "" };
            var raw = SdkInvoke.CallRef(new HiddenReader(), "ReadFromDBFData", args, 3);

            Assert.Equal(0, SdkInvoke.ToInt(raw, "read"));
            Assert.Equal("<rows app='12' dbf='DATA1'/>", args[3]);
        }

        [Fact]
        public void CallRef_NonZeroEnumStatus_ComesBackAsItsNumber()
        {
            var args = new object?[] { 12, "", "DATA1", "" };
            Assert.Equal(7, SdkInvoke.ToInt(SdkInvoke.CallRef(new HiddenReader(), "ReadFromDBFData", args, 3), "read"));
        }

        [Fact]
        public void Call_ConvertsStringToNumber_And_CharToString()
        {
            var reader = new HiddenReader();
            Assert.True(SdkInvoke.ToBool(SdkInvoke.Call(reader, "CanUseNewApis", "2024", 'I'), "probe"));
            Assert.Equal("I", reader.SeenModule);
            Assert.False(SdkInvoke.ToBool(SdkInvoke.Call(reader, "CanUseNewApis", 2019, "I"), "probe"));
        }

        [Fact]
        public void Call_EnumParameter_AcceptsNumberOrName_And_NumberBecomesString()
        {
            var reader = new HiddenReader();
            SdkInvoke.Call(reader, "Typed", 1, 2025);
            Assert.Equal(FakeTaxType.Partnership, reader.SeenType);
            Assert.Equal("2025", reader.SeenYear);

            SdkInvoke.Call(reader, "Typed", "corporate", "2025");
            Assert.Equal(FakeTaxType.Corporate, reader.SeenType);
        }

        [Fact]
        public void Set_EnumProperty_FromOrdinal_And_StringProperty()
        {
            var client = new HiddenClient();
            SdkInvoke.Set(client, "TaxType", 2);
            SdkInvoke.Set(client, "ClientID", "ZZTEST1");
            Assert.Equal(FakeTaxType.Corporate, client.TaxType);
            Assert.Equal("ZZTEST1", client.ClientID);
        }

        [Fact]
        public void Call_UnknownMethod_NamesWhatTheObjectOffers()
        {
            var ex = Assert.Throws<MissingMethodException>(() => SdkInvoke.Call(new HiddenReader(), "ReadDbf", 1));
            Assert.Contains("ReadDbf", ex.Message);
            Assert.Contains("ReadFromDBFData(Int32 appId, String dataPath, String dbf, ref String xml)", ex.Message);
        }

        [Fact]
        public void Call_WrongArgumentCount_IsAMissingMethod()
        {
            Assert.Throws<MissingMethodException>(() => SdkInvoke.Call(new HiddenReader(), "CanUseNewApis", 2024));
        }

        [Fact]
        public void Call_ArgumentThatCannotFit_IsAMissingMethod_NotACrashInsideTheSdk()
        {
            var ex = Assert.Throws<MissingMethodException>(() => SdkInvoke.Call(new HiddenReader(), "CanUseNewApis", "twenty", "I"));
            Assert.Contains("CanUseNewApis(Int32 year, String module)", ex.Message);
        }

        [Fact]
        public void Call_SdkException_SurfacesUnwrapped()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => SdkInvoke.Call(new HiddenReader(), "Boom"));
            Assert.Equal("sdk said no", ex.Message);
        }

        [Fact]
        public void Set_UnknownProperty_Throws()
        {
            Assert.Throws<MissingMemberException>(() => SdkInvoke.Set(new HiddenClient(), "Nope", 1));
        }

        [Fact]
        public void ConvertArg_CharWhereNumberExpected_Refuses()
        {
            Assert.Throws<InvalidCastException>(() => SdkInvoke.ConvertArg(typeof(int), 'I'));
        }

        [Fact]
        public void ToInt_Null_Throws()
        {
            Assert.Throws<InvalidCastException>(() => SdkInvoke.ToInt(null, "x"));
        }

        [Theory]
        [InlineData(FakeTpsdkStatus.ConsentDenied, 0)]
        [InlineData(FakeTpsdkStatus.AccessGranted, 1)]
        [InlineData(FakeTpsdkStatus.VersionBlocked, 2)]
        [InlineData(FakeTpsdkStatus.NotSignedIn, 3)]
        [InlineData(FakeTpsdkStatus.LacerteTaxSetupRequired, 4)]
        public void MapTpsdkStatus_ManagedEnum_GoesByName_NotByNumber(FakeTpsdkStatus status, int offset)
        {
            Assert.Equal(StatusCodes.ConsentDenied + offset, SdkAccess.MapTpsdkStatus((object)status));
        }

        [Fact]
        public void MapTpsdkStatus_Number_KeepsTheDocumentedOrder()
        {
            Assert.Equal(StatusCodes.ConsentDenied + 1, SdkAccess.MapTpsdkStatus((object)1));
            Assert.Equal(StatusCodes.ConsentDenied + 3, SdkAccess.MapTpsdkStatus((object)(short)3));
        }
    }
}
