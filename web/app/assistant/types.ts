export type AssistantKpi = {
  key: string;
  labelEn: string;
  labelAr: string;
  value: string;
  subtextEn: string;
  subtextAr: string;
  accent: string;
};

export type AssistantBreakdown = {
  labelEn: string;
  labelAr: string;
  percent: number;
  count: number;
  detailEn: string;
  detailAr: string;
};

export type AssistantSource = {
  featureId: string;
  featureVersion: number;
  title: string;
  district: string | null;
  areaSqM: number;
  category: string;
  path: string;
};

export type AssistantSuggestedAction = {
  labelEn: string;
  labelAr: string;
  prompt: string;
  toolHint?: string | null;
  exportToken?: string | null;
  planId?: string | null;
  featureId?: string | null;
};

export type AssistantDocumentItem = {
  sourceType: string;
  documentId: string;
  versionNo: number;
  featureId: string | null;
  parcelLabel: string | null;
  title: string;
  originalFilename: string;
  fileExtension: string;
  contentType: string;
  sizeBytes: number;
  uploadedAt: string;
  approved: boolean;
  canOpen: boolean;
  previewUrl: string | null;
  downloadUrl: string | null;
  inspectUrl: string | null;
};

export type AssistantTableColumn = {
  key: string;
  labelEn: string;
  labelAr: string;
  numeric: boolean;
};

export type AssistantTablePreview = {
  exportToken: string;
  totalRows: number;
  page: number;
  pageSize: number;
  columns: AssistantTableColumn[];
  rows: Record<string, string | number | boolean | null>[];
  grandTotals: Record<string, string | number | null>;
};

export type AssistantComparisonItem = {
  requestedInput: string;
  resolvedEntity: string;
  registeredInSystem: boolean;
  parcelCount: number;
  totalAreaSqM: number;
  netAreaSqM: number;
  totalAreaFeddan: number;
  netAreaFeddan: number;
  transactedCount: number;
  transactedPercent: number;
  licensedCount: number;
  licensedPercent: number;
  violationCount: number;
  avgHealthScore: number;
  featureIds: string[];
};

export type AssistantComparisonPayload = {
  entityType: string;
  feddanFactor: number;
  items: AssistantComparisonItem[];
};

export type AssistantGeometryDiff = {
  areaBeforeSqM: number;
  areaAfterSqM: number;
  deltaPercent: number;
  centroidShiftMetres: number;
};

export type AssistantHistoryEntry = {
  requestId: string;
  operation: string;
  status: string;
  actorName: string | null;
  reviewerName: string | null;
  occurredAt: string;
  notes: string | null;
  isDraft: boolean;
  geometryDiff: AssistantGeometryDiff | null;
};

export type AssistantQualityIssue = {
  featureId: string;
  parcelNumber: string;
  district: string;
  category: string;
  healthScore: number;
  colorBand: string;
  areaSqM: number;
  overdueTasks: number;
  gapCodes: string[];
  fixPath: string;
};

export type AssistantQualityAuditPayload = {
  auditedCount: number;
  flaggedCount: number;
  cleanCount: number;
  thresholdDays: number;
  gapCounts: Record<string, number>;
  items: AssistantQualityIssue[];
};

export type AssistantLayoutResult = {
  templateId: string | null;
  templateName: string;
  parcelNumber: string;
  featureId: string;
  orientation: "portrait" | "landscape" | string;
  widthPx: number;
  heightPx: number;
  mode: string;
  svgMarkup: string;
  backgroundImageUrl: string | null;
  slotsJson: string | null;
  downloadPdfUrl: string;
  downloadSvgUrl: string;
};

export type AssistantOrSummary = {
  trackedCount: number;
  releasedCount: number;
  serviceCount: number;
  holdCount: number;
  totalValueAtRiskAddressed: number;
  totalReleaseValue: number;
  totalReleasedAreaSqM: number;
  totalReleasedAreaFeddan: number;
  populationCovered: number;
  clustersCoveredCount: number;
  clustersTotalCount: number;
  antiCannibalizationConflictsPrevented: number;
};

export type AssistantOrAssignment = {
  featureId: string;
  parcelNumber: string;
  district: string;
  category: string;
  healthScore: number;
  colorBand: string;
  areaSqM: number;
  valueAtRisk: number;
  releaseValue: number;
  action: "track" | "release" | "service" | "hold" | string;
  whySelectedEn: string;
  whySelectedAr: string;
};

export type AssistantOrCluster = {
  clusterId: string;
  name: string;
  population: number;
  covered: boolean;
  servingParcels: string[];
};

export type AssistantOrPayload = {
  planId: string;
  status: string;
  solverBackend: string;
  solveTimeMs: number;
  optimalityGap: number;
  weights: Record<string, number>;
  relaxedConstraints: string[];
  summary: AssistantOrSummary;
  assignments: AssistantOrAssignment[];
  coveredClusters: AssistantOrCluster[];
};

export type MatchCandidate = {
  featureId: string;
  label: string;
  district: string | null;
  project: string | null;
};

export type AssistantReplyPayload = {
  lang?: "ar" | "en";
  sessionId?: string;
  sessionTitle?: string;
  status: "Answered" | "ChooseParcel" | "NoEvidence" | "NotRegistered" | "Stopped" | string;
  toolName?: string;
  mode?: "portfolio" | "parcel" | string;
  provider?: string;
  fastPath?: boolean;
  promptTokens?: number;
  completionTokens?: number;
  cachedTokens?: number;
  estimatedCostUsd?: number;
  latencyMs?: number;
  verifierPassed?: boolean;
  answerEn?: string;
  answerAr?: string;
  kpis?: AssistantKpi[];
  breakdown?: AssistantBreakdown[];
  facts?: Record<string, string>;
  sources?: AssistantSource[];
  highlightFeatureIds?: string[];
  highlightExtent?: number[] | null;
  highlightReasonEn?: string | null;
  highlightReasonAr?: string | null;
  exportToken?: string | null;
  table?: AssistantTablePreview | null;
  documents?: AssistantDocumentItem[] | null;
  comparison?: AssistantComparisonPayload | null;
  history?: AssistantHistoryEntry[] | null;
  qualityAudit?: AssistantQualityAuditPayload | null;
  layout?: AssistantLayoutResult | null;
  optimization?: AssistantOrPayload | null;
  followups?: AssistantSuggestedAction[];
  matches?: MatchCandidate[] | null;
};

export type SessionSummaryDto = {
  sessionId: string;
  title: string;
  isPinned: boolean;
  isArchived: boolean;
  messageCount: number;
  createdAt: string;
  updatedAt: string;
  activeContext?: {
    activeFeatureIds?: string[];
    activeParcelLabel?: string | null;
    activeDistrict?: string | null;
    activeDeveloper?: string | null;
    lastToolName?: string | null;
    lastExportId?: string | null;
    lastPlanId?: string | null;
    preferredLang?: string;
  };
};

export type SessionMessageDto = {
  messageId: string;
  turnIndex: number;
  role: "user" | "assistant" | string;
  contentText: string;
  toolName?: string | null;
  structuredPayload?: AssistantReplyPayload | null;
  createdAt: string;
};

export type SessionDetailDto = {
  session: SessionSummaryDto;
  messages: SessionMessageDto[];
};

export type ConversationTurn = {
  id: string;
  question: string;
  parcelHint?: string;
  askedAt: string;
  answeredAt?: string;
  streaming?: boolean;
  statusStep?: string;
  reply: AssistantReplyPayload;
};

export type LayoutSlot = {
  key: string;
  xPct: number;
  yPct: number;
  wPct: number;
  hPct: number;
  fontSizePx?: number;
  textColor?: string;
  fontWeight?: number;
  maskBackgroundColor?: string;
};

export type LayoutTemplateItem = {
  templateId: string;
  name: string;
  orientation: "portrait" | "landscape";
  mimeType: string;
  widthPx: number;
  heightPx: number;
  slotsJson: string;
  createdAt: string;
  isActive: boolean;
  backgroundUrl: string;
};

export type HealthScoreItem = {
  featureId: string;
  parcelNumber: string;
  district: string;
  developer: string;
  landUse: string;
  category: string;
  score: number;
  colorBand: "Green" | "Blue" | "Yellow" | "Red" | string;
  statusLabelEn: string;
  statusLabelAr: string;
  areaSqM: number;
  areaFeddan: number;
  valueAtRisk: number;
  releaseValue: number;
};

export type FollowupItem = {
  followupId: string;
  planId: string | null;
  featureId: string;
  parcelNumber: string;
  district: string;
  healthScore: number;
  colorBand: string;
  actionType: string;
  status: "open" | "in_progress" | "resolved" | "closed" | string;
  targetDate: string | null;
  notes: string | null;
  updatedAt: string;
};

export type OrPlanListItem = {
  planId: string;
  status: string;
  createdAt: string;
  params?: Record<string, unknown>;
  result: AssistantOrPayload;
};

export type OrPlanCompareResult = {
  scenarioA: AssistantOrPayload;
  scenarioB: AssistantOrPayload;
  deltas: {
    trackedDelta: number;
    releasedDelta: number;
    serviceDelta: number;
    releasedAreaSqMDelta: number;
    populationCoveredDelta: number;
    valueAtRiskDelta: number;
  };
  actionChanges: {
    featureId: string;
    parcelNumber: string;
    district: string;
    areaSqM: number;
    actionA: string;
    actionB: string;
  }[];
};
