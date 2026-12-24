# v1 过渡测试逐例对照

> 状态：持续更新
> 最后更新：2026-12-24

## 阅读方式

首列使用非 Live 运行报告中的类名、用例名和数据行。第二列列出有交集的 v2 断言，破折号表示旧行为单独保留。第三列说明旧行为或对照范围。对照不等于等价替换，任何一行都不能据此删除。归档边界见 [README.md](../../README.md)，迁移决策见 [0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md)。

正文对照见 [ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs)。采集对照见 [RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs)、[ReleaseTests.cs](../../tests/k-spider-crawler-tests/ReleaseTests.cs) 与 [RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs)。其中 `RoundLiveTests` 的数据库验证需另跑 Live。

## 逐例对照

| v1 用例 | v2 对照 | 保留边界 |
| --- | --- | --- |
| `ClsArticleSpiderTest.ExtractNextDataFromRealDetailPage` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParseContentKeepsBlockquoteAndLinkText` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParseContentMapsDetailFieldsSegmentsAndImages` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParseContentThrowsOnBrokenOrigin` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParseListPageCursorUsesOldestCtimeUntilEmptyPage` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParseListPageMapsFieldsAndCategory` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParseListPageSkipsAdsAndExternalLinks` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParsePinjianPageMapsFieldsAndSkipsSubjectCards` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParsePinjianPageSkipsAdAndExternalItems` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.ParsePinjianPageThrowsOnMissingArticleArray` | — | 财联社栏目、鉴赏和富文本 |
| `ClsArticleSpiderTest.PinjianColumnIsExposed` | — | 财联社栏目、鉴赏和富文本 |
| `ClsNewsSpiderTest.BuildQueryStringSortsKeysAndDropsEmptyValues` | — | 财联社快讯签名与游标 |
| `ClsNewsSpiderTest.ParseFlashPageFallbackToBriefWhenTitleEmpty` | — | 财联社快讯签名与游标 |
| `ClsNewsSpiderTest.ParseFlashPageLevelMapping` | — | 财联社快讯签名与游标 |
| `ClsNewsSpiderTest.ParseFlashPageMapCompleteRecord` | — | 财联社快讯签名与游标 |
| `ClsNewsSpiderTest.ParseFlashPageNextCursorIsOldestCtimePlusOne` | — | 财联社快讯签名与游标 |
| `ClsNewsSpiderTest.ParseFlashPageThrowOnErrorErrno` | — | 财联社快讯签名与游标 |
| `ClsNewsSpiderTest.SignMatchesVerifiedVector` | — | 财联社快讯签名与游标 |
| `ClsRealDataTest.ParseRealCursorChainContinuesOlder` | — | 财联社快讯实样 |
| `ClsRealDataTest.ParseRealItemWithImageExtractsImage` | — | 财联社快讯实样 |
| `ClsRealDataTest.ParseRealPageMapEveryFlashRecord` | — | 财联社快讯实样 |
| `CninfoAnnouncementSpiderTest.ParseAnnouncementPageMapsFields` | — | 巨潮公告字段 |
| `CninfoAnnouncementSpiderTest.ParseAnnouncementPageSkipsBrokenItems` | — | 巨潮公告字段 |
| `CninfoAnnouncementSpiderTest.ParseAnnouncementPageStripsHighlightTags` | — | 巨潮公告字段 |
| `CninfoAnnouncementSpiderTest.ParseAnnouncementPageThrowsOnMissingArray` | — | 巨潮公告字段 |
| `DfContentSpiderTest.ParseArticleBaseInfo` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseCollectImageFromParagraph` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseFilterKnownAdText` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseParagraphTextIntoContentText` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseSkipParagraphWithClassAttribute` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseSkipUnknownHtmlTag` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseTableToJsonValue` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseThrowWhenDataNodeMissing` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseThrowWhenResponseNotJson` | — | 东方财富结构化正文 |
| `DfContentSpiderTest.ParseUnorderedListToJsonValue` | — | 东方财富结构化正文 |
| `DfRankingSpiderTest.ParseBlockTradePageMapsCounterpart` | — | 东方财富排行与报表 |
| `DfRankingSpiderTest.ParseLhbPageMapsFieldsAndRowKey` | — | 东方财富排行与报表 |
| `DfRankingSpiderTest.ParseMarginPageUsesCodeAsRowKey` | — | 东方财富排行与报表 |
| `DfRankingSpiderTest.ParseReportPageHandlesEmptyWindowAndErrors` | — | 东方财富排行与报表 |
| `DfRankingSpiderTest.ParseReportPageSkipsBrokenItems` | — | 东方财富排行与报表 |
| `DfRealDataTest.ExtractArticleParamFromRealUrlForms` | — | 东方财富新闻实样 |
| `DfRealDataTest.ParseListResponseReturnEmptyWhenListEmpty` | — | 东方财富新闻实样 |
| `DfRealDataTest.ParseListResponseThrowWhenDataMissing` | — | 东方财富新闻实样 |
| `DfRealDataTest.ParseRealArticleJsonBuildStructuredContent` | — | 东方财富新闻实样 |
| `DfRealDataTest.ParseRealListResponseMapEveryItem` | — | 东方财富新闻实样 |
| `DfRealDataTest.ParseRealListResponseTakeCategoryFromArgument` | — | 东方财富新闻实样 |
| `DfRealDataTest.RealListUrlsAreDistinctForNewsUrlDedup` | — | 东方财富新闻实样 |
| `DfResearchReportSpiderTest.DetailUrlTemplateMatchesKind` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseIndustryReportPageHasNoStockDimension` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseMacroReportPageLeavesRatingEmpty` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseReportPageSkipsItemsWithoutKeyFields` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseReportPageThrowsOnMissingDataArray` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseStockReportPageMapsFields` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseSummaryExtractsParagraphs` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseSummaryThrowsOnMissingRegion` | — | 东方财富研报 |
| `DfResearchReportSpiderTest.ParseSummaryWorksOnIndustryAndMacroPages` | — | 东方财富研报 |
| `GelonghuiNewsSpiderTest.ParseFlashPageExtractsStocksAndLevels` | — | 格隆汇快讯 |
| `GelonghuiNewsSpiderTest.ParseFlashPageMapsFields` | — | 格隆汇快讯 |
| `GelonghuiNewsSpiderTest.ParseFlashPageSkipsBrokenItems` | — | 格隆汇快讯 |
| `GelonghuiNewsSpiderTest.ParseFlashPageThrowsOnErrorAndMissingResult` | — | 格隆汇快讯 |
| `HttpClientToolsTest.AcceptEncodingShouldBeHandledByDecompressHandler` | — | 旧客户端压缩协商 |
| `Jin10ArticleSpiderTest.BadEnvelopeThrows` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ParseDetailExtractsFigureImage` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ParseDetailMapsContentAndImages` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ParseListPageMapsFields` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ParseListPageSkipsNonNewsItems` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ParseListPageSkipsVipItemsAndKeepsPaging` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ParseListPageStopsOnShortPage` | — | 金十文章与权限标记 |
| `Jin10ArticleSpiderTest.ReadIsPaidReadsDetailVipFlag` | — | 金十文章与权限标记 |
| `Jin10RealDataTest.ArticleTypeItemKeepTitleAndImage` | — | 金十快讯实样 |
| `Jin10RealDataTest.ParseFlashPageThrowOnErrorStatus` | — | 金十快讯实样 |
| `Jin10RealDataTest.ParseRealLevelFromImportant` | — | 金十快讯实样 |
| `Jin10RealDataTest.ParseRealPageMapEveryFlashRecord` | — | 金十快讯实样 |
| `Jin10RealDataTest.ParseRealSecondPageContinuesOlderWithBoundaryRepeat` | — | 金十快讯实样 |
| `Jin10RealDataTest.PlusLockedItemFallbackToVipTitle` | — | 金十快讯实样 |
| `Jin10RealDataTest.PlusLockedItemWithoutAnyPublicContentSkipped` | — | 金十快讯实样 |
| `JobDependencyTest.AllSpiderJobsConstructorDependenciesAreResolvable` | — | 旧作业构造与依赖注册 |
| `JobDependencyTest.ResearchReportDaoIsRegistered` | — | 旧作业构造与依赖注册 |
| `JsonUtilTest.GetJsonKeepChineseUnescaped` | — | 旧序列化工具 |
| `JsonUtilTest.GetJsonRoundTrip` | — | 旧序列化工具 |
| `ListToolsTest.PartitionChunkSizeLargerThanList` | — | 旧分组工具 |
| `ListToolsTest.PartitionEmptyList` | — | 旧分组工具 |
| `ListToolsTest.PartitionEvenSplit` | — | 旧分组工具 |
| `ListToolsTest.PartitionRemainderChunk` | — | 旧分组工具 |
| `LootDropDatasetSpiderTest.ContentHashIsStableAndSensitive` | — | 创业数据集接口 |
| `LootDropDatasetSpiderTest.ParseContentRangeTotalReadsPostgrestHeader` | — | 创业数据集接口 |
| `LootDropDatasetSpiderTest.ParseEdgeRowCleansDirtyStrings` | — | 创业数据集接口 |
| `LootDropDatasetSpiderTest.ParseNonArrayResponseFailsExplicitly` | — | 创业数据集接口 |
| `LootDropDatasetSpiderTest.ParseStartupPageMapsFields` | — | 创业数据集接口 |
| `NbdArticleSpiderTest.ParseContentExtractsParagraphsAndTime` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文提取，旧结构化字段保留 |
| `NbdArticleSpiderTest.ParseContentThrowsOnMissingEditor` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文缺失，旧异常条件保留 |
| `NbdArticleSpiderTest.ParseListPageMapsFields` | `RuleTests.FinancePresetsResolveMatchingArticle` | 仅财经列表选取与详情配对 |
| `NbdArticleSpiderTest.ParseListPageSkipsNonArticleAnchors` | `RuleTests.FinancePresetsResolveMatchingArticle` | 仅财经列表选取与详情配对 |
| `NbdArticleSpiderTest.ParseListPageThrowsOnEmptyPage` | `RuleTests.FinancePresetsResolveMatchingArticle` | 仅财经列表选取与详情配对 |
| `NewsSourceRegistryTest.EverySourceColumnHasIdAndName` | — | 旧来源编号与注册表 |
| `NewsSourceRegistryTest.FlashRegistryContainsAllFlashSources` | — | 旧来源编号与注册表 |
| `NewsSourceRegistryTest.ParserCodeUniqueAndReplayRoutingFallsBack` | `ReleaseTests.RegistryResolvesMatchedReleaseAndPreservesExactItem` | 仅注册与匹配，保留旧来源集合 |
| `NewsSourceRegistryTest.RegistryReturnNullForUnknownSource` | — | 旧来源编号与注册表 |
| `NewsSourceRegistryTest.SameSiteMayOwnBothPipelines` | — | 旧来源编号与注册表 |
| `NewsSourceRegistryTest.SourceCategoryUsesOwnNumberRange` | — | 旧来源编号与注册表 |
| `NewsSourceRegistryTest.WebRegistryContainsEnabledSources` | `ReleaseTests.RegistryResolvesMatchedReleaseAndPreservesExactItem` | 仅注册与匹配，保留旧来源集合 |
| `NewsSpiderTest.DfSpiderColumnsMatchResourceList` | — | 东方财富注册和结构化模型 |
| `NewsSpiderTest.DfSpiderParseContentMapsModelAndImages` | — | 东方财富注册和结构化模型 |
| `NewsSpiderTest.RegistryRegisterDfSource` | — | 东方财富注册和结构化模型 |
| `NewsSpiderTest.RegistryReturnNullForUnknownSource` | — | 东方财富注册和结构化模型 |
| `PolicySpiderTest.CsrcParseDocumentExtractsMetaAndContent` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文提取，旧结构化字段保留 |
| `PolicySpiderTest.CsrcParseDocumentThrowsOnMissingContainer` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文缺失，旧异常条件保留 |
| `PolicySpiderTest.CsrcParseListPageMapsFields` | `RuleTests.CsrcKeepsOnlyHeadOfficeNewsAndResolvesOriginalLinks` | 仅总会要闻 |
| `PolicySpiderTest.PolicyRegistryContainsTwoSources` | `ReleaseTests.RegistryResolvesMatchedReleaseAndPreservesExactItem` | 仅注册与匹配，保留旧来源集合 |
| `PolicySpiderTest.StatsParseDocumentExtractsContentAndAttachments` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文提取，旧结构化字段保留 |
| `PolicySpiderTest.StatsParseDocumentThrowsOnMissingContainer` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文缺失，旧异常条件保留 |
| `PolicySpiderTest.StatsParseListPageMapsFieldsAndDedups` | `RuleTests.StatsPresetPreservesExistingKeysAndRecoversTargets` | 仅统计局条目和键 |
| `PolicySpiderTest.StatsParseListPageSkipsForeignLinks` | `ReleaseTests.NormalizesDisplayLinksAndRejectsForeignOrMalformedTargets` | 仅跨域链接防护 |
| `SinaArticleSpiderTest.ParseColumnPageMapsFieldsAndDerivesYearFromUrl` | — | 新浪专栏与滚动稿分页规则不同 |
| `SinaArticleSpiderTest.ParseColumnPageSkipsItemsWithoutDateOrDocUrl` | — | 新浪专栏与滚动稿分页规则不同 |
| `SinaArticleSpiderTest.ParseContentKeepsBlockquoteText` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文提取，旧结构化字段保留 |
| `SinaArticleSpiderTest.ParseContentMapsDetailFieldsSegmentsAndImages` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文提取，旧结构化字段保留 |
| `SinaArticleSpiderTest.ParseContentThrowsOnBrokenOrigin` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文缺失，旧异常条件保留 |
| `SinaArticleSpiderTest.ParseRollListPageCursorIsNextPageNumber` | `RoundLiveTests.RecheckEveryPageAndDetail` | 仅翻页请求，保留旧游标取值 |
| `SinaArticleSpiderTest.ParseRollListPageMapsFieldsAndCategory` | `RuleTests.FinancePresetsResolveMatchingArticle` | 仅财经列表选取与详情配对 |
| `SinaRealDataTest.FallbackTitleAndUrlWhenMissing` | — | 新浪快讯与滚动稿分属不同来源 |
| `SinaRealDataTest.ParseFlashPageThrowOnErrorStatus` | — | 新浪快讯与滚动稿分属不同来源 |
| `SinaRealDataTest.ParseRealPageMapEveryFlashRecord` | — | 新浪快讯与滚动稿分属不同来源 |
| `SinaRealDataTest.ParseRealSecondPageContinuesOlder` | — | 新浪快讯与滚动稿分属不同来源 |
| `SinaRealDataTest.ParseRealStockListFromExt` | — | 新浪快讯与滚动稿分属不同来源 |
| `SpiderLootDropStartupDaoTest.UpsertSqlKeepsSourceIdAndHashGuard` | — | 创业数据集写入规则 |
| `SpiderNewsBatchDaoTest.BlankSqlStaysEmpty` | — | 旧批量 SQL 拼接 |
| `SpiderNewsBatchDaoTest.MultiRowSqlTrailingSemicolonIsRemoved` | — | 旧批量 SQL 拼接 |
| `SpiderNewsBatchDaoTest.ReturningLikeTextInsideValueStaysIntact` | — | 旧批量 SQL 拼接 |
| `SpiderNewsBatchDaoTest.SingleRowReturningTailIsRemoved` | — | 旧批量 SQL 拼接 |
| `SpiderNewsBatchDaoTest.SingleRowSqlWithoutSemicolonIsKeptIntact` | — | 旧批量 SQL 拼接 |
| `StringToolsTest.ChatToLowerNonLetterUnchanged` | — | 旧字符串工具 |
| `StringToolsTest.ChatToLowerUppercaseToLowercase` | — | 旧字符串工具 |
| `StringToolsTest.ChatToUpperLowercaseToUppercase` | — | 旧字符串工具 |
| `StringToolsTest.ChatToUpperNonLetterUnchanged` | — | 旧字符串工具 |
| `StringToolsTest.UnderlineToCamelCaseEmptyString` | — | 旧字符串工具 |
| `StringToolsTest.UnderlineToCamelCaseFirstCapitalized` | — | 旧字符串工具 |
| `StringToolsTest.UnderlineToCamelCaseFirstNotCapitalized` | — | 旧字符串工具 |
| `StringToolsTest.UnderlineToCamelCaseNoUnderline` | — | 旧字符串工具 |
| `ThsArticleSpiderTest.ParseContentExtractsParagraphsAndTime` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文提取，旧结构化字段保留 |
| `ThsArticleSpiderTest.ParseContentThrowsOnMissingRegion` | `ArticleTests.ParsesRegisteredResponseAndRejectsMissingBody` | 正文缺失，旧异常条件保留 |
| `ThsArticleSpiderTest.ParseListPageMapsFields` | `RuleTests.ThsPreservesGbkItemsAndUpgradesOnlySameSiteNews` | 仅同花顺当日列表与链接 |
| `ThsArticleSpiderTest.ParseListPageThrowsOnMissingContainer` | `RuleTests.ThsPreservesGbkItemsAndUpgradesOnlySameSiteNews` | 仅同花顺当日列表与链接 |
| `ThsArticleSpiderTest.ParseListPageTwoPagesHaveNoOverlapAndCursorAdvances` | `RuleTests.ThsPreservesGbkItemsAndUpgradesOnlySameSiteNews` | 仅同花顺当日列表与链接 |
| `ThsNewsSpiderTest.ParseFlashPageMapsFields` | — | 同花顺快讯独有数据格式 |
| `ThsNewsSpiderTest.ParseFlashPageMapsNormalImportLevel` | — | 同花顺快讯独有数据格式 |
| `ThsNewsSpiderTest.ParseFlashPageSkipsBrokenItems` | — | 同花顺快讯独有数据格式 |
| `ThsNewsSpiderTest.ParseFlashPageStopsOnShortPage` | — | 同花顺快讯独有数据格式 |
| `ThsNewsSpiderTest.ParseFlashPageThrowsOnErrorAndMissingList` | — | 同花顺快讯独有数据格式 |
| `TimeToolsTest.GetDateByBackSlashFormat` | — | 旧时间工具 |
| `TimeToolsTest.GetDateByStrikethroughFormat` | — | 旧时间工具 |
| `TimeToolsTest.GetDateThrowOnFormatMismatch` | — | 旧时间工具 |
| `TimeToolsTest.GetDiffInSecondsPositive` | — | 旧时间工具 |
| `VerificationDetectorTest.BusinessItemFieldsAreNotRiskControl` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.CaptchaWordInArticleBodyIsNotChallenge` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.DetectCaptchaByProseMarkerWithForm` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.DetectCloudflareByMitigatedHeader` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.DetectCloudflareChallengePage` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectImageCaptcha` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectJsCookieGate ("verify_acw_sc_v2.html")` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectJsCookieGate ("verify_jsl_clearance.html")` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectRiskControlInJsonPayload` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.DetectServerGateOnlyWithRetryAfter` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.DetectSliderCaptcha ("verify_aliyun_waf_captcha.html")` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectSliderCaptcha ("verify_slider_aliyun.html")` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectSliderCaptcha ("verify_slider_geetest.html")` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectSmsCaptcha` | `RuleTests.ChallengeStopsBeforeContentSelection` | 同组限制页，旧分类细节保留 |
| `VerificationDetectorTest.DetectTransportGateByStatus (401,AccessDenied)` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.DetectTransportGateByStatus (403,AccessDenied)` | `ReleaseTests.GatewayHonorsCooldownAndCancellation` | 仅拒绝响应与重定向边界 |
| `VerificationDetectorTest.DetectTransportGateByStatus (412,AccessDenied)` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.DetectTransportGateByStatus (429,RateLimited)` | `RoundLiveTests.DeniedResponseHonorsHeader` | 仅重试日期与限流 |
| `VerificationDetectorTest.DetectVerifyRedirect` | `ReleaseTests.GatewayHonorsCooldownAndCancellation` | 仅拒绝响应与重定向边界 |
| `VerificationDetectorTest.EnvelopeRiskMessageIsRiskControl` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.LongHtmlPageWithCookieScriptIsNotJsGate` | — | 旧检测器的细分判据 |
| `VerificationDetectorTest.PlainRedirectIsNotChallenge` | `ReleaseTests.GatewayHonorsCooldownAndCancellation` | 仅拒绝响应与重定向边界 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_article_detail.html")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_article_detail_rich.html")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_depth_list_1000_page1.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_depth_list_1000_page2.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_roll_page1.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_roll_page2.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("cls_roll_with_image.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("df_article_real.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("df_list_344.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("jin10_flash_page1.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("jin10_flash_page2.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("sina_live_page1.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("sina_live_page2.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("wscn_live_page1.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RealBusinessPayloadIsNotChallenge ("wscn_live_page2.json")` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.RetryAfterHttpDateIsParsed` | `RoundLiveTests.DeniedResponseHonorsHeader` | 仅重试日期与限流 |
| `VerificationDetectorTest.SignatureErrorIsNotRiskControl` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationDetectorTest.SourceSideValidationMessageIsNotRiskControl` | `RuleTests.RestrictionMentionsRemainContent` | 仅正常正文对照，旧误报样本保留 |
| `VerificationPipelineTest.AllSolversFailedEntersCooldownAndAsksForManualAttention` | — | 旧验证求解流程 |
| `VerificationPipelineTest.ConcurrentCallReusesFreshSession` | — | 旧验证求解流程 |
| `VerificationPipelineTest.CookieRelatedChallengeDropsStaleSession` | — | 旧验证求解流程 |
| `VerificationPipelineTest.DisabledPolicyOnlyDetects` | — | 旧验证求解流程 |
| `VerificationPipelineTest.KindBlockedByPolicyAsksForManualAttention` | — | 旧验证求解流程 |
| `VerificationPipelineTest.NormalResponseIsNotChallenged` | — | 旧验证求解流程 |
| `VerificationPipelineTest.RateLimitedBacksOffByRetryAfterWithoutEscalating` | `RoundLiveTests.DeniedResponseHonorsHeader` | 仅限流等待 |
| `VerificationPipelineTest.RiskControlBacksOffWithoutEscalating` | — | 旧验证求解流程 |
| `VerificationPipelineTest.SolvedChallengeStoresSessionForReplay` | — | 旧验证求解流程 |
| `VerificationPipelineTest.SolverTimeoutFallsThroughToNextSolver` | — | 旧验证求解流程 |
| `VerificationPipelineTest.SolversRunByCostAscendingAndStopAtFirstSuccess` | — | 旧验证求解流程 |
| `VerificationPipelineTest.UnrelatedChallengeKeepsSession` | — | 旧验证求解流程 |
| `VerificationPipelineTest.WithKindsAddsToDefaultsInsteadOfReplacing` | — | 旧验证求解流程 |
| `VerificationSessionStoreTest.CookieHeaderJoinsAllCookiesAndKeepsLastDuplicate` | — | 旧验证会话缓存 |
| `VerificationSessionStoreTest.ExpiredSessionIsDroppedOnRead` | — | 旧验证会话缓存 |
| `VerificationSessionStoreTest.HostLookupIsCaseInsensitive` | — | 旧验证会话缓存 |
| `VerificationSessionStoreTest.RemoveClearsSession` | — | 旧验证会话缓存 |
| `VerificationSessionStoreTest.SetThenGetReturnsSession` | — | 旧验证会话缓存 |
| `VerificationSessionStoreTest.UnknownHostReturnsNull` | — | 旧验证会话缓存 |
| `VerifiedHttpTest.SessionReplaySendsOneFreshCookieWithoutDuplicates` | — | 旧 Cookie 重放 |
| `WscnArticleSpiderTest.CategoryInferencePrefersVerticalOverBroad` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.CursorContinuesToOlderPageWithoutOverlap` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ListMarksPaidItemsAndNormalizesUrl` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ListSkipsNonArticleLayoutAndMissingFields` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ParseDetailMapsContentSegmentsAndImages` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ParseListPageMapsFieldsAndInfersCategory` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ParseListPageThrowsOnErrorStatusAndEmptyData` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ParsePaidDetailStillParsesTruncatedBody` | — | 华尔街见闻文章与付费标记 |
| `WscnArticleSpiderTest.ReadIsPaidReadsDetailFlag` | — | 华尔街见闻文章与付费标记 |
| `WscnRealDataTest.FallbackTitleToContentWhenTitleMissing` | — | 华尔街见闻快讯 |
| `WscnRealDataTest.ParseFlashPageThrowOnErrorCode` | — | 华尔街见闻快讯 |
| `WscnRealDataTest.ParseRealLevelFromScore` | — | 华尔街见闻快讯 |
| `WscnRealDataTest.ParseRealPageMapEveryFlashRecord` | — | 华尔街见闻快讯 |
| `WscnRealDataTest.ParseRealSecondPageContinuesOlder` | — | 华尔街见闻快讯 |
