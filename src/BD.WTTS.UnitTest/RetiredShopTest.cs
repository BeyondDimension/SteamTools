using BD.Common.Services;
using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using HttpClientFactory = System.Net.Http.Client.IHttpClientFactory;

namespace BD.WTTS.UnitTest;

public sealed class RetiredShopTest
{
    [Test]
    public async Task LegacyShopCallsDoNotCreateAClientOrShowAToast()
    {
        var http = new Mock<HttpClientFactory>(MockBehavior.Strict);
        var toast = new Mock<IToast>(MockBehavior.Strict);
        IMicroServiceClient client = new MicroServiceClient(
            NullLoggerFactory.Instance, http.Object, Mock.Of<IHttpPlatformHelperService>(),
            Mock.Of<IUserManager>(), toast.Object,
            Options.Create(new AppSettings { ApiBaseUrl = "https://example.invalid/" }),
            Mock.Of<IModelValidator>(), Mock.Of<IApplicationVersionService>());

        var goods = await client.Shop.RecommendGoods();
        var token = await client.Shop.GetShopUserTokenAsync();

        Assert.Multiple(() =>
        {
            Assert.That(goods.Code, Is.EqualTo(ApiRspCode.NotFound));
            Assert.That(token.Code, Is.EqualTo(ApiRspCode.NotFound));
            Assert.That(http.Invocations, Is.Empty);
            Assert.That(toast.Invocations, Is.Empty);
        });
    }
}
