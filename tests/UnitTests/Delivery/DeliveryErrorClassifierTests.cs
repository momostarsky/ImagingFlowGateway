using ImagingFlow.Gateway.Delivery;

namespace ImagingFlow.Gateway.UnitTests.Delivery;

public sealed class DeliveryErrorClassifierTests
{
    [Theory]
    [InlineData("DESTINATION_UNAVAILABLE")]
    [InlineData("OBJECT_NOT_FOUND")]
    [InlineData("INVALID_OBJECT_PATH")]
    [InlineData("OBJECT_FILE_MISSING")]
    [InlineData("INVALID_REQUEST")]
    [InlineData("INVALID_DICOM_FILE")]
    [InlineData("UNSUPPORTED_SOP_CLASS")]
    [InlineData("UNSUPPORTED_TRANSFER_SYNTAX")]
    [InlineData("ASSOCIATION_REJECTED")]
    public void Classify_PermanentErrorCode_ReturnsPermanent(string errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Permanent, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData("DELIVERY_TIMEOUT")]
    [InlineData("DELIVERY_ERROR")]
    [InlineData("NO_RESPONSE")]
    public void Classify_RetryableErrorCode_ReturnsRetryable(string errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Retryable, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData("ASSOCIATION_ABORTED")]
    [InlineData("DELIVERY_UNKNOWN")]
    public void Classify_UnknownErrorCode_ReturnsUnknown(string errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Unknown, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("UNRECOGNIZED_CODE")]
    [InlineData("C_STORE_")]
    [InlineData("C_STORE_ZZZZ")]
    public void Classify_EmptyUnknownOrUnparseableCode_ReturnsUnknown(string? errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Unknown, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData("c_store_a701")]
    [InlineData("  C_STORE_0110  ")]
    [InlineData("C_STORE_0213")]
    public void Classify_RetryableCStoreStatus_ReturnsRetryable(string errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Retryable, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData("C_STORE_A7FF")]
    [InlineData("C_STORE_A702")]
    [InlineData("c_store_a700")]
    public void Classify_ResourceGroupCStoreStatus_ReturnsRetryable(string errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Retryable, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData("C_STORE_C000")]
    [InlineData("C_STORE_0122")]
    [InlineData("C_STORE_8001")]
    [InlineData("C_STORE_A801")]
    public void Classify_NonRetryableCStoreStatus_ReturnsPermanent(string errorCode)
    {
        Assert.Equal(DeliveryErrorCategory.Permanent, DeliveryErrorClassifier.Classify(errorCode));
    }

    [Theory]
    [InlineData((ushort)0x0110)]
    [InlineData((ushort)0x0213)]
    [InlineData((ushort)0xA700)]
    [InlineData((ushort)0xA701)]
    [InlineData((ushort)0xA7FF)]
    public void ClassifyStatusCode_RetryableStatus_ReturnsRetryable(ushort statusCode)
    {
        Assert.Equal(DeliveryErrorCategory.Retryable, DeliveryErrorClassifier.ClassifyStatusCode(statusCode));
        Assert.True(DeliveryErrorClassifier.IsRetryableStatusCode(statusCode));
    }

    [Theory]
    [InlineData((ushort)0x0000)]
    [InlineData((ushort)0xC000)]
    [InlineData((ushort)0x0122)]
    [InlineData((ushort)0xA800)]
    [InlineData((ushort)0x0111)]
    public void ClassifyStatusCode_NonRetryableStatus_ReturnsPermanent(ushort statusCode)
    {
        Assert.Equal(DeliveryErrorCategory.Permanent, DeliveryErrorClassifier.ClassifyStatusCode(statusCode));
        Assert.False(DeliveryErrorClassifier.IsRetryableStatusCode(statusCode));
    }

    [Fact]
    public void Classify_IsCaseInsensitiveAndTrims()
    {
        Assert.Equal(DeliveryErrorCategory.Permanent, DeliveryErrorClassifier.Classify("  association_rejected  "));
        Assert.Equal(DeliveryErrorCategory.Retryable, DeliveryErrorClassifier.Classify("no_response"));
        Assert.Equal(DeliveryErrorCategory.Unknown, DeliveryErrorClassifier.Classify(" association_aborted "));
    }

    [Fact]
    public void Constants_AssociationAbortedErrorCode_ClassifiesAsUnknown()
    {
        Assert.Equal("ASSOCIATION_ABORTED", DeliveryErrorClassifier.AssociationAbortedErrorCode);
        Assert.Equal(
            DeliveryErrorCategory.Unknown,
            DeliveryErrorClassifier.Classify(DeliveryErrorClassifier.AssociationAbortedErrorCode));
    }
}
