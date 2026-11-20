// Minimal SDK test doubles. Unused SDK operations deliberately fail.
class ImageStub : GxIAPINET.IImageData {
    public override void Destroy() => throw new System.NotSupportedException();
    public override GxIAPINET.GX_FRAME_STATUS_LIST GetStatus() => throw new System.NotSupportedException();
    public override System.UInt64 GetPayloadSize() => throw new System.NotSupportedException();
    public override System.UInt64 GetWidth() => throw new System.NotSupportedException();
    public override System.UInt64 GetHeight() => throw new System.NotSupportedException();
    public override GxIAPINET.GX_PIXEL_FORMAT_ENTRY GetPixelFormat() => throw new System.NotSupportedException();
    public override System.UInt64 GetFrameID() => throw new System.NotSupportedException();
    public override System.UInt64 GetTimeStamp() => throw new System.NotSupportedException();
    public override System.IntPtr GetBuffer() => throw new System.NotSupportedException();
    public override System.IntPtr ConvertToRaw8(GxIAPINET.GX_VALID_BIT_LIST @emValidBits) => throw new System.NotSupportedException();
    public override System.IntPtr ConvertToRGB24(GxIAPINET.GX_VALID_BIT_LIST @emValidBits, GxIAPINET.GX_BAYER_CONVERT_TYPE_LIST @emConvertType, System.Boolean @bFlip) => throw new System.NotSupportedException();
    public override System.IntPtr ImageProcess(GxIAPINET.IImageProcessConfig @objCfg) => throw new System.NotSupportedException();
}
class FrameStub : GxIAPINET.IFrameData {
}
class StreamStub : GxIAPINET.IGXStream {
    public override void StartGrab() => throw new System.NotSupportedException();
    public override void StopGrab() => throw new System.NotSupportedException();
    public override void RegisterCaptureCallback(System.Object @objUserParam, GxIAPINET.CaptureDelegate @delCaptureFun) => throw new System.NotSupportedException();
    public override void UnregisterCaptureCallback() => throw new System.NotSupportedException();
    public override GxIAPINET.IImageData GetImage(System.UInt32 @nTimeout) => throw new System.NotSupportedException();
    public override GxIAPINET.IImageData GetImageNoThrow(System.UInt32 @nTimeout) => throw new System.NotSupportedException();
    public override GxIAPINET.IFrameData DQBuf(System.UInt32 @nTimeout) => throw new System.NotSupportedException();
    public override void QBuf(GxIAPINET.IFrameData @frameData) => throw new System.NotSupportedException();
    public override GxIAPINET.IGXFeatureControl GetFeatureControl() => throw new System.NotSupportedException();
    public override void FlushQueue() => throw new System.NotSupportedException();
    public override void Close() => throw new System.NotSupportedException();
    public override void SetAcqusitionBufferNumber(System.UInt64 @nBufferNum) => throw new System.NotSupportedException();
    public override System.UInt32 GetOptimalPacketSize() => throw new System.NotSupportedException();
    public override System.UInt64 GetPayloadSize() => throw new System.NotSupportedException();
}
class FeaturesStub : GxIAPINET.IGXFeatureControl {
    public override void GetFeatureNameList(System.Collections.Generic.List<System.String> @listFeatureNameList) => throw new System.NotSupportedException();
    public override GxIAPINET.GX_FEATURE_TYPE GetFeatureType(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override System.Boolean IsImplemented(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override System.Boolean IsReadable(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override System.Boolean IsWritable(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.IIntFeature GetIntFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.IFloatFeature GetFloatFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.IEnumFeature GetEnumFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.IBoolFeature GetBoolFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.IStringFeature GetStringFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.ICommandFeature GetCommandFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.IRegisterFeature GetRegisterFeature(System.String @strFeatureName) => throw new System.NotSupportedException();
    public override GxIAPINET.GX_FEATURE_CALLBACK_HANDLE RegisterFeatureCallback(System.String @strFeatureName, System.Object @objUserParam, GxIAPINET.FeatureDelegate @delFeatureNotify) => throw new System.NotSupportedException();
    public override void UnregisterFeatureCallback(GxIAPINET.GX_FEATURE_CALLBACK_HANDLE @hCallback) => throw new System.NotSupportedException();
    public override void ReadPort(System.UInt64 @uiAddress, System.Byte[] @pBuffer, System.UInt32 @piSize) => throw new System.NotSupportedException();
    public override void WritePort(System.UInt64 @uiAddress, System.Byte[] @pBuffer, System.UInt32 @piSize) => throw new System.NotSupportedException();
    public override void ReadPortStacked(GxIAPINET.GX_REGISTER_STACK_ENTRY[] @arrEntries, ref System.UInt32 @nNumEntries) => throw new System.NotSupportedException();
    public override void WritePortStacked(GxIAPINET.GX_REGISTER_STACK_ENTRY[] @arrEntries, ref System.UInt32 @nNumEntries) => throw new System.NotSupportedException();
    public override void FeatureSave(System.String @strFilePath) => throw new System.NotSupportedException();
    public override void FeatureLoad(System.String @strFilePath) => throw new System.NotSupportedException();
    public override void FeatureSaveW(System.String @strWFilePath) => throw new System.NotSupportedException();
    public override void FeatureLoadW(System.String @strWFilePath) => throw new System.NotSupportedException();
}
class EnumStub : GxIAPINET.IEnumFeature {
    public override System.Collections.Generic.List<System.String> GetEnumEntryList() => throw new System.NotSupportedException();
    public override System.String GetValue() => throw new System.NotSupportedException();
    public override void SetValue(System.String @strValue) => throw new System.NotSupportedException();
}
class CommandStub : GxIAPINET.ICommandFeature {
    public override void Execute() => throw new System.NotSupportedException();
}
class FloatStub : GxIAPINET.IFloatFeature {
    public override System.Double GetMin() => throw new System.NotSupportedException();
    public override System.Double GetMax() => throw new System.NotSupportedException();
    public override System.Boolean HasInc() => throw new System.NotSupportedException();
    public override System.Double GetInc() => throw new System.NotSupportedException();
    public override System.String GetUnit() => throw new System.NotSupportedException();
    public override System.Double GetValue() => throw new System.NotSupportedException();
    public override void SetValue(System.Double @dValue) => throw new System.NotSupportedException();
}
