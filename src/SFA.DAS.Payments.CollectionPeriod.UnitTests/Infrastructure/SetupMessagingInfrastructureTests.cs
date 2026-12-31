using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using SFA.DAS.Payments.CollectionPeriod.Infrastructure.Messaging;
using Azure;
using Azure.Messaging.ServiceBus;

namespace SFA.DAS.Payments.CollectionPeriod.UnitTests.Infrastructure
{
    [TestFixture]
    public class SetupMessagingInfrastructureTests
    {
        private SetupMessagingInfrastructure _sut;
        private Mock<ILogger<SetupMessagingInfrastructure>> _loggerMock;
        private IConfiguration _configuration;
        private Mock<ServiceBusAdministrationClient> _adminClientMock;
        private Mock<Func<string, ServiceBusAdministrationClient>> _factoryMock;
        private const string NamespaceName = "test.servicebus.windows.net";
        private const string QueueName = "collection-period";
        private const string TopicName = "payments";
        private const string SubscriptionName = "collection-period";
        private const string RuleName = "PeriodEndStoppedEvent";
        private const string ExpectedFilter = "[NServiceBus.EnclosedMessageTypes] LIKE '%SFA.DAS.Payments.PeriodEnd.Messages.Events.PeriodEndStoppedEvent%'";

        [SetUp]
        public void SetUp()
        {
            _loggerMock = new Mock<ILogger<SetupMessagingInfrastructure>>();
            _adminClientMock = new Mock<ServiceBusAdministrationClient>(MockBehavior.Strict);
            _factoryMock = new Mock<Func<string, ServiceBusAdministrationClient>>(MockBehavior.Strict);
            _sut = CreateSut();
        }
        
        [Test]
        public async Task StartAsync_ShouldLogWarning_IfConfigValuesMissing()
        {
            // Arrange: missing required config values
            var inMemorySettings = new Dictionary<string, string>
            {
                // Intentionally leave out required connection strings and values
            };
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(inMemorySettings)
                .Build();
            var factory = new Mock<Func<string, ServiceBusAdministrationClient>>(MockBehavior.Strict);

            _sut = new SetupMessagingInfrastructure(_loggerMock.Object, _configuration, factory.Object);

            // Act
            await _sut.StartAsync(CancellationToken.None);

            // Assert: LogWarning should be called
            _loggerMock.Verify(
                x => x.Log(
                    LogLevel.Warning,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("One or more required configuration values are missing")),
                    It.IsAny<Exception>(),
                    (Func<It.IsAnyType, Exception, string>)It.IsAny<object>()),
                Times.Once);
        }

        [Test]
        public async Task InitialiseQueue_WhenExists_SkipsCreation()
        {
            QueueExists(true);
            await _sut.InitialiseCollectionPeriodQueue(_adminClientMock.Object, QueueName);
            _adminClientMock.Verify(x => x.QueueExistsAsync(QueueName, CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task InitialiseQueue_WhenMissing_CreatesWithExpectedOptions()
        {
            QueueExists(false);
            _adminClientMock.Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None)).ReturnsAsync(ResponseOf<QueueProperties>(null!));
            await _sut.InitialiseCollectionPeriodQueue(_adminClientMock.Object, QueueName);
            _adminClientMock.Verify(x => x.CreateQueueAsync(It.Is<CreateQueueOptions>(o =>
                o.Name == QueueName && o.DefaultMessageTimeToLive == TimeSpan.FromDays(7) &&
                o.DeadLetteringOnMessageExpiration && o.LockDuration == TimeSpan.FromMinutes(5) &&
                o.MaxDeliveryCount == 50 && o.MaxSizeInMegabytes == 5120), CancellationToken.None), Times.Once);
        }

        [TestCaseSource(nameof(ConflictExceptions))]
        public async Task InitialiseQueue_WhenCreatedConcurrently_DoesNotThrow(Exception exception)
        {
            QueueExists(false);
            _adminClientMock.Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None)).ThrowsAsync(exception);
            await _sut.InitialiseCollectionPeriodQueue(_adminClientMock.Object, QueueName);
            _adminClientMock.Verify(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None), Times.Once);
        }

        [TestCaseSource(nameof(UnexpectedExceptions))]
        public void InitialiseQueue_WhenCreationFails_Rethrows(Exception exception)
        {
            QueueExists(false);
            _adminClientMock.Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None)).ThrowsAsync(exception);
            Assert.That(Assert.CatchAsync(() => _sut.InitialiseCollectionPeriodQueue(_adminClientMock.Object, QueueName)), Is.SameAs(exception));
        }

        [Test]
        public async Task InitialiseSubscription_WhenExists_SkipsCreation()
        {
            SubscriptionExists(true);
            await _sut.InitialiseCollectionPeriodSubscription(_adminClientMock.Object, TopicName, SubscriptionName, QueueName);
            _adminClientMock.Verify(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task InitialiseSubscription_WhenMissing_CreatesWithExpectedOptions()
        {
            SubscriptionExists(false);
            _adminClientMock.Setup(x => x.CreateSubscriptionAsync(It.IsAny<CreateSubscriptionOptions>(), CancellationToken.None)).ReturnsAsync(ResponseOf<SubscriptionProperties>(null!));
            await _sut.InitialiseCollectionPeriodSubscription(_adminClientMock.Object, TopicName, SubscriptionName, QueueName);
            _adminClientMock.Verify(x => x.CreateSubscriptionAsync(It.Is<CreateSubscriptionOptions>(o =>
                o.TopicName == TopicName && o.SubscriptionName == SubscriptionName &&
                o.DefaultMessageTimeToLive == TimeSpan.FromDays(7) && o.DeadLetteringOnMessageExpiration &&
                o.LockDuration == TimeSpan.FromMinutes(5) && o.MaxDeliveryCount == 50 &&
                o.ForwardTo == QueueName), CancellationToken.None), Times.Once);
        }

        [TestCaseSource(nameof(ConflictExceptions))]
        public async Task InitialiseSubscription_WhenCreatedConcurrently_DoesNotThrow(Exception exception)
        {
            SubscriptionExists(false);
            _adminClientMock.Setup(x => x.CreateSubscriptionAsync(It.IsAny<CreateSubscriptionOptions>(), CancellationToken.None)).ThrowsAsync(exception);
            await _sut.InitialiseCollectionPeriodSubscription(_adminClientMock.Object, TopicName, SubscriptionName, QueueName);
            _adminClientMock.Verify(x => x.CreateSubscriptionAsync(It.IsAny<CreateSubscriptionOptions>(), CancellationToken.None), Times.Once);
        }

        [TestCaseSource(nameof(UnexpectedExceptions))]
        public void InitialiseSubscription_WhenCreationFails_Rethrows(Exception exception)
        {
            SubscriptionExists(false);
            _adminClientMock.Setup(x => x.CreateSubscriptionAsync(It.IsAny<CreateSubscriptionOptions>(), CancellationToken.None)).ThrowsAsync(exception);
            Assert.That(Assert.CatchAsync(() => _sut.InitialiseCollectionPeriodSubscription(_adminClientMock.Object, TopicName, SubscriptionName, QueueName)), Is.SameAs(exception));
        }

        [Test]
        public async Task CreateFilter_WhenSubscriptionMissing_SkipsCreation()
        {
            SubscriptionExists(false);
            await _sut.CreatePeriodEndStoppedEventFilter(_adminClientMock.Object, TopicName, SubscriptionName);
            _adminClientMock.Verify(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task CreateFilter_WhenRuleExists_SkipsCreation()
        {
            SubscriptionExists(true);
            RuleExists(true);
            DefaultRuleExists(false);
            await _sut.CreatePeriodEndStoppedEventFilter(_adminClientMock.Object, TopicName, SubscriptionName);
            _adminClientMock.Verify(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, RuleName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task CreateFilter_WhenRuleMissing_CreatesExpectedFilter()
        {
            SubscriptionExists(true);
            RuleExists(false);
            DefaultRuleExists(false);
            _adminClientMock.Setup(x => x.CreateRuleAsync(TopicName, SubscriptionName, It.IsAny<CreateRuleOptions>(), CancellationToken.None)).ReturnsAsync(ResponseOf<RuleProperties>(null!));
            await _sut.CreatePeriodEndStoppedEventFilter(_adminClientMock.Object, TopicName, SubscriptionName);
            _adminClientMock.Verify(x => x.CreateRuleAsync(TopicName, SubscriptionName, It.Is<CreateRuleOptions>(o =>
                o.Name == RuleName && o.Filter is SqlRuleFilter && ((SqlRuleFilter)o.Filter).SqlExpression == ExpectedFilter), CancellationToken.None), Times.Once);
        }

        [TestCaseSource(nameof(UnexpectedExceptions))]
        public void CreateFilter_WhenCreationFails_Rethrows(Exception exception)
        {
            SubscriptionExists(true);
            RuleExists(false);
            _adminClientMock.Setup(x => x.CreateRuleAsync(TopicName, SubscriptionName, It.IsAny<CreateRuleOptions>(), CancellationToken.None)).ThrowsAsync(exception);
            Assert.That(Assert.CatchAsync(() => _sut.CreatePeriodEndStoppedEventFilter(_adminClientMock.Object, TopicName, SubscriptionName)), Is.SameAs(exception));
        }

        [TestCase("ServiceBusNamespace", null)]
        [TestCase("CollectionPeriodQueueName", null)]
        [TestCase("PaymentsTopicName", null)]
        [TestCase("CollectionPeriodSubscriptionName", null)]
        [TestCase("ServiceBusNamespace", "")]
        [TestCase("CollectionPeriodQueueName", "")]
        [TestCase("PaymentsTopicName", "")]
        [TestCase("CollectionPeriodSubscriptionName", "")]
        public async Task StartAsync_WhenConfigurationMissing_SkipsSetup(string key, string? value)
        {
            await CreateSut(key, value).StartAsync(CancellationToken.None);
            _factoryMock.VerifyNoOtherCalls();
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task StartAsync_WhenConfigurationValid_CreatesInfrastructureInOrder()
        {
            _factoryMock.Setup(x => x(NamespaceName)).Returns(_adminClientMock.Object);
            var sequence = new MockSequence();
            _adminClientMock.InSequence(sequence).Setup(x => x.QueueExistsAsync(QueueName, CancellationToken.None)).ReturnsAsync(ResponseOf(false));
            _adminClientMock.InSequence(sequence).Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None)).ReturnsAsync(ResponseOf<QueueProperties>(null!));
            _adminClientMock.InSequence(sequence).Setup(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None)).ReturnsAsync(ResponseOf(false));
            _adminClientMock.InSequence(sequence).Setup(x => x.CreateSubscriptionAsync(It.IsAny<CreateSubscriptionOptions>(), CancellationToken.None)).ReturnsAsync(ResponseOf<SubscriptionProperties>(null!));
            _adminClientMock.InSequence(sequence).Setup(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None)).ReturnsAsync(ResponseOf(true));
            _adminClientMock.InSequence(sequence).Setup(x => x.RuleExistsAsync(TopicName, SubscriptionName, RuleName, CancellationToken.None)).ReturnsAsync(ResponseOf(false));
            _adminClientMock.InSequence(sequence).Setup(x => x.CreateRuleAsync(TopicName, SubscriptionName, It.IsAny<CreateRuleOptions>(), CancellationToken.None)).ReturnsAsync(ResponseOf<RuleProperties>(null!));
            _adminClientMock.InSequence(sequence).Setup(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None)).ReturnsAsync(ResponseOf(false));

            await _sut.StartAsync(CancellationToken.None);
            _factoryMock.Verify(x => x(NamespaceName), Times.Once);
            _adminClientMock.Verify(x => x.QueueExistsAsync(QueueName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None), Times.Exactly(2));
            _adminClientMock.Verify(x => x.CreateSubscriptionAsync(It.IsAny<CreateSubscriptionOptions>(), CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, RuleName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.CreateRuleAsync(TopicName, SubscriptionName, It.IsAny<CreateRuleOptions>(), CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task StartAsync_WhenInfrastructureExists_DoesNotCreateResources()
        {
            _factoryMock.Setup(x => x(NamespaceName)).Returns(_adminClientMock.Object);
            QueueExists(true);
            SubscriptionExists(true);
            RuleExists(true);
            DefaultRuleExists(false);
            await _sut.StartAsync(CancellationToken.None);
            _adminClientMock.Verify(x => x.QueueExistsAsync(QueueName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None), Times.Exactly(2));
            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, RuleName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public void StartAsync_WhenQueueCreationFails_StopsProvisioning()
        {
            var exception = new RequestFailedException(403, "Forbidden");
            _factoryMock.Setup(x => x(NamespaceName)).Returns(_adminClientMock.Object);
            QueueExists(false);
            _adminClientMock.Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None)).ThrowsAsync(exception);
            Assert.That(Assert.CatchAsync(() => _sut.StartAsync(CancellationToken.None)), Is.SameAs(exception));
            _adminClientMock.Verify(x => x.QueueExistsAsync(QueueName, CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), CancellationToken.None), Times.Once);
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task StopAsync_DoesNotAccessInfrastructure()
        {
            await _sut.StopAsync(CancellationToken.None);
            _factoryMock.VerifyNoOtherCalls();
            _adminClientMock.VerifyNoOtherCalls();
        }

        [Test]
        public async Task CreateFilter_WhenDefaultRuleExists_DeletesDefaultRule()
        {
            SubscriptionExists(true);
            RuleExists(true);

            _adminClientMock.Setup(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None)).ReturnsAsync(ResponseOf(true));
            _adminClientMock.Setup(x => x.DeleteRuleAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None)).ReturnsAsync(Mock.Of<Response>());

            await _sut.CreatePeriodEndStoppedEventFilter(_adminClientMock.Object, TopicName, SubscriptionName);

            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.DeleteRuleAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Once);
        }

        [Test]
        public async Task CreateFilter_WhenDefaultRuleMissing_SkipsDeletion()
        {
            SubscriptionExists(true);
            RuleExists(true);

            _adminClientMock.Setup(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None)).ReturnsAsync(ResponseOf(false));

            await _sut.CreatePeriodEndStoppedEventFilter(_adminClientMock.Object, TopicName, SubscriptionName);

            _adminClientMock.Verify(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Once);
            _adminClientMock.Verify(x => x.DeleteRuleAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None), Times.Never);
        }

        private SetupMessagingInfrastructure CreateSut(string? missingKey = null, string? missingValue = null)
        {
            var settings = new Dictionary<string, string?>
            {
                ["ServiceBusNamespace"] = NamespaceName,
                ["CollectionPeriodQueueName"] = QueueName,
                ["PaymentsTopicName"] = TopicName,
                ["CollectionPeriodSubscriptionName"] = SubscriptionName
            };
            if (missingKey != null) settings[missingKey] = missingValue;

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            return new SetupMessagingInfrastructure(_loggerMock.Object, configuration, _factoryMock.Object);
        }

        private static Response<T> ResponseOf<T>(T value) =>
            Response.FromValue(value, Mock.Of<Response>());

        private static IEnumerable<TestCaseData> ConflictExceptions()
        {
            yield return new TestCaseData(new ServiceBusException("Already exists", ServiceBusFailureReason.MessagingEntityAlreadyExists));
            yield return new TestCaseData(new RequestFailedException(409, "Already exists"));
        }

        private static IEnumerable<TestCaseData> UnexpectedExceptions()
        {
            yield return new TestCaseData(new RequestFailedException(403, "Forbidden"));
            yield return new TestCaseData(new ServiceBusException("Unavailable", ServiceBusFailureReason.ServiceBusy));
        }

        private void QueueExists(bool exists) => _adminClientMock.Setup(x => x.QueueExistsAsync(QueueName, CancellationToken.None)).ReturnsAsync(ResponseOf(exists));
        private void SubscriptionExists(bool exists) => _adminClientMock.Setup(x => x.SubscriptionExistsAsync(TopicName, SubscriptionName, CancellationToken.None)).ReturnsAsync(ResponseOf(exists));
        private void RuleExists(bool exists) => _adminClientMock.Setup(x => x.RuleExistsAsync(TopicName, SubscriptionName, RuleName, CancellationToken.None)).ReturnsAsync(ResponseOf(exists));
        private void DefaultRuleExists(bool exists) => _adminClientMock.Setup(x => x.RuleExistsAsync(TopicName, SubscriptionName, "$Default", CancellationToken.None)).ReturnsAsync(ResponseOf(exists));
    }
}
