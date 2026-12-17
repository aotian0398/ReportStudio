<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">表格</h1>
        <p class="rs-page-subtitle">支持 SQL 模式与基础结构化配置（分组 / 排序 / 列等），复杂关联可使用 JSON 编辑。</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">刷新</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">新增表格</v-btn>
      </div>
    </div>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions"
          label="按项目筛选"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-text-field
          v-model="keyword"
          label="搜索表格"
          placeholder="名称、ID 或说明"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">共 <b>{{ filteredTables.length }}</b> 个表格</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>表格列表</span>
        <v-btn size="small" color="primary" variant="flat" prepend-icon="mdi-plus" @click="openNew">新增表格</v-btn>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>
        <div v-else-if="!filteredTables.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-table-plus" size="30" />
          </div>
          <div class="rs-empty-title">{{ keyword || projectFilter !== '全部项目' ? '没有匹配的表格' : '还没有表格' }}</div>
          <div class="rs-empty-text">把常用的筛选、分组汇总或 SQL 结果保存成表格，即可在多个模板中重复引用。</div>
          <v-btn class="mt-4" color="primary" prepend-icon="mdi-plus" @click="openNew">新增表格</v-btn>
        </div>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 250px">名称</th>
              <th style="width: 160px">ID</th>
              <th style="width: 120px">项目</th>
              <th style="width: 100px">类型</th>
              <th style="min-width: 200px">说明</th>
              <th style="width: 200px">操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in filteredTables" :key="t.id">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon purple">
                    <v-icon icon="mdi-table-large" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name">{{ t.name }}</div>
                    <div class="sub">{{ t.groupBy ? `按 ${t.groupBy} 分组` : t.sql ? 'SQL 结果集' : '明细结果集' }}</div>
                  </div>
                </div>
              </td>
              <td><span class="rs-code">{{ t.id }}</span></td>
              <td>
                <v-chip size="x-small" variant="tonal" color="primary">{{ t.project || '默认项目' }}</v-chip>
              </td>
              <td>
                <v-chip size="small" variant="tonal" :color="tableTypeColor(t)">{{ tableType(t) }}</v-chip>
              </td>
              <td class="text-medium-emphasis">{{ t.description || '暂无' }}</td>
              <td>
                <div class="rs-row-actions">
                  <v-btn size="small" variant="text" prepend-icon="mdi-eye-outline" @click="preview(t)">预览</v-btn>
                  <v-btn size="small" variant="text" prepend-icon="mdi-pencil-outline" @click="openEdit(t)">编辑</v-btn>
                  <v-btn size="small" variant="text" icon="mdi-folder-outline" title="移动到文件夹" @click="askFolder(t)" />
                  <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="remove(t)" />
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="previewOpen" max-width="1620">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              表格预览
              <div class="dialog-subtitle">{{ previewTitle }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="previewOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-progress-linear v-if="previewLoading" indeterminate color="primary" class="mb-4" />
          <v-alert v-else-if="previewError" type="error" variant="tonal">
            <div style="white-space: pre-wrap; word-break: break-word">{{ previewError }}</div>
          </v-alert>
          <div v-else-if="previewData">
            <div class="d-flex align-center justify-between flex-wrap ga-2 mb-3">
              <span class="rs-count">
                共 <b>{{ previewData.totalRows ?? 0 }}</b> 行，当前显示前
                <b>{{ (previewData.rows || []).length }}</b> 行
              </span>
              <v-chip size="x-small" variant="tonal" color="primary">{{ (previewData.columns || []).length }} 列</v-chip>
            </div>
            <div class="preview-scroll">
              <v-table density="compact" class="preview-table">
                <thead>
                  <tr>
                    <th v-for="(c, i) in previewData.columns || []" :key="i">
                      {{ typeof c === 'object' && c ? c.name || c.columnName || JSON.stringify(c) : c }}
                    </th>
                  </tr>
                </thead>
                <tbody>
                  <tr
                    v-for="(row, ri) in previewData.displayRows || previewData.rows || []"
                    :key="ri"
                    :style="ri === previewData.summaryRowIndex ? 'font-weight:600;background:var(--rs-surface-muted)' : ''"
                  >
                    <td v-for="(cell, ci) in row" :key="ci">{{ cell }}</td>
                  </tr>
                </tbody>
              </v-table>
            </div>
            <v-alert v-if="previewData.warnings && previewData.warnings.length" type="warning" variant="tonal" class="mt-3">
              <div v-for="(w, i) in previewData.warnings" :key="i" style="white-space: pre-wrap; word-break: break-word">{{ w }}</div>
            </v-alert>
          </div>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="outlined" prepend-icon="mdi-microsoft-excel" :loading="exporting" @click="exportPreview('xlsx')">导出 Excel</v-btn>
          <v-btn variant="outlined" prepend-icon="mdi-file-delimited-outline" :loading="exporting" @click="exportPreview('csv')">导出 CSV</v-btn>
          <v-btn variant="text" @click="previewOpen = false">关闭</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="modalOpen" max-width="980" persistent scrollable>
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              {{ editing ? '编辑表格' : '新增表格' }}
              <div class="dialog-subtitle">配置明细、分组汇总或 SQL 结果集，保存后可在模板中引用。</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="modalOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-btn-toggle v-model="mode" mandatory divided density="compact" class="mb-4">
            <v-btn value="structured" prepend-icon="mdi-table-cog">结构化</v-btn>
            <v-btn value="sql" prepend-icon="mdi-console">SQL</v-btn>
          </v-btn-toggle>

          <div class="rs-form-grid">
            <v-text-field v-model="form.name" label="名称" class="mb-2" />
            <v-text-field v-model="form.id" label="ID（字母数字_-）" :disabled="editing" placeholder="tbl_xxx" class="mb-2" />
            <v-select v-model="form.project" :items="projectChoices" label="所属项目" density="compact" variant="outlined" hide-details class="mb-2" />
            <v-text-field v-model="form.description" label="说明（可选）" class="mb-2" />
            <v-combobox
              v-model="form.numberFormat"
              :items="formatOptions"
              item-title="title"
              item-value="value"
              :return-object="false"
              label="数字列默认格式（可留空）"
              placeholder="#,##0.##"
              density="compact"
              variant="outlined"
              hide-details
              clearable
              class="mb-2"
            />
          </div>

          <template v-if="mode === 'structured'">
            <div class="rs-form-grid">
              <v-select
                v-model="form.sourceKind"
                :items="sourceKindOptions"
                item-title="title"
                item-value="value"
                label="主来源类型"
                class="mb-2"
                @update:model-value="onBaseSourceChange"
              />
              <v-select
                v-model="form.sourceId"
                :items="sourceOptions(form.sourceKind)"
                item-title="name"
                item-value="id"
                label="主来源"
                class="mb-2"
                @update:model-value="onBaseSourceChange"
              />
              <v-text-field v-model="form.groupBy" label="分组字段（可选，留空为明细）" class="mb-2" />
              <v-text-field v-model="form.orderBy" label="排序字段（可选）" class="mb-2" />
              <v-text-field v-model.number="form.limit" label="限制行数（可选）" type="number" class="mb-2" />
            </div>
            <v-checkbox v-model="form.descending" label="按排序字段倒序" density="compact" hide-details class="mb-3" />

            <div class="rs-form-section">
              <div class="rs-form-section-title">列定义（可选）</div>
              <div v-for="(col, idx) in form.columns" :key="idx" class="d-flex ga-2 mb-2 flex-wrap align-center">
                <v-text-field v-model="col.name" label="列名" density="compact" variant="outlined" hide-details style="max-width: 140px" />
                <v-select
                  v-model="col.kind"
                  :items="columnKindOptions"
                  item-title="title"
                  item-value="value"
                  label="类型"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 130px"
                />
                <v-text-field
                  v-if="col.kind === 'expression'"
                  v-model="col.expression"
                  label="表达式"
                  placeholder="[合格数] / ifnull([总数], 1)"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="flex-grow-1"
                  style="min-width: 220px"
                />
                <template v-else>
                  <v-text-field v-model="col.field" label="字段" density="compact" variant="outlined" hide-details style="max-width: 140px" />
                  <v-text-field v-if="col.kind === 'agg'" v-model="col.agg" label="聚合" density="compact" variant="outlined" hide-details style="max-width: 120px" />
                </template>
                <v-combobox
                  v-model="col.format"
                  :items="formatOptions"
                  item-title="title"
                  item-value="value"
                  :return-object="false"
                  label="格式"
                  density="compact"
                  variant="outlined"
                  hide-details
                  clearable
                  style="max-width: 190px"
                />
                <v-text-field
                  v-model.number="col.width"
                  type="number"
                  label="列宽(px)"
                  density="compact"
                  variant="outlined"
                  hide-details
                  clearable
                  style="max-width: 110px"
                />
                <v-btn
                  size="small"
                  variant="text"
                  :icon="hasColorRule(col) ? 'mdi-palette' : 'mdi-palette-outline'"
                  :color="hasColorRule(col) ? 'deep-orange' : undefined"
                  :title="colorRuleLabel(col)"
                  @click="openColorRule(idx)"
                />
                <v-btn
                  size="small"
                  variant="text"
                  icon="mdi-arrow-up"
                  title="上移"
                  :disabled="idx === 0"
                  @click="moveColumn(idx, -1)"
                />
                <v-btn
                  size="small"
                  variant="text"
                  icon="mdi-arrow-down"
                  title="下移"
                  :disabled="idx === form.columns.length - 1"
                  @click="moveColumn(idx, 1)"
                />
                <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="form.columns.splice(idx, 1)" />
              </div>
              <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addColumn">添加列</v-btn>
              <div class="text-caption rs-muted mt-1">列的先后顺序就是输出顺序，用每行的 ↑ / ↓ 调整（例如把「年网格」上移到「周被动」后面）。</div>
              <div class="text-caption rs-muted mt-2">
                格式留空时数字列使用表级默认（未设置则是 <code>#,##0.##</code>）；填 <code>0.##</code> 或
                <code>0</code> 可去掉千分位，日期可填 <code>yyyy-MM-dd</code>。
              </div>
              <div class="text-caption rs-muted mt-1">
                在 Word 模板的单元格标签后加 <code>color:</code> / <code>rank:</code> 可条件着色，
                例如 <code v-pre>{{t:表格.列名|rank:top3=red,bottom3=green}}</code>、
                <code v-pre>{{t:表格.列名|color:&gt;100=red,&lt;50=green|0.00}}</code>。
              </div>
              <div class="text-caption rs-muted mt-1">
                类型选「表达式」可加计算列：用 <code>[列名]</code> 引用本表已定义的列，支持
                <code>+ - * / %</code> 与数学 <code>abs / round / floor / ceil / sqrt / min / max</code>、
                逻辑 <code>if / ifnull / coalesce / isnull / gt / lt / gte / lte / eq / neq</code>、
                文本 <code>concat / len / trim / lower / upper / left / right / replace / substring / split_part / strpos / starts_with</code>、
                日期 <code>today / now / year / month / day / last_day / date_trunc / date_add / date_sub / date_diff</code>。
                例：<code>date_diff([登记日期], today(), "day")</code>、<code>substring([工单号], 1, 4)</code>。
                例：合格率（0 到 1 小数）<code>[合格数] / ifnull([总数], 1)</code>，格式填 <code>0.00%</code>；
                若想直接算成百分数（如 93.5），表达式后面 <code>* 100</code>、格式填 <code>0.0</code>。
              </div>
            </div>

            <div class="rs-form-section">
              <div class="rs-form-section-title">汇总行（可选）</div>
              <v-checkbox
                v-model="form.summaryEnabled"
                label="在表格里加一行汇总（合计）"
                density="compact"
                hide-details
                class="mb-2"
              />
              <template v-if="form.summaryEnabled">
                <div class="d-flex ga-2 flex-wrap align-center mb-2">
                  <v-select
                    v-model="form.summaryPosition"
                    :items="summaryPositionOptions"
                    item-title="title"
                    item-value="value"
                    label="位置"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 130px"
                  />
                  <v-text-field
                    v-model="form.summaryLabel"
                    label="标签（如 合计）"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 170px"
                  />
                  <v-select
                    v-model="form.summaryLabelColumn"
                    :items="columnNameOptions"
                    label="标签所在列"
                    density="compact"
                    variant="outlined"
                    hide-details
                    clearable
                    style="max-width: 180px"
                  />
                  <v-checkbox v-model="form.summaryBold" label="加粗" density="compact" hide-details />
                </div>
                <div
                  v-for="(cell, idx) in form.summaryCells"
                  :key="'sum' + idx"
                  class="d-flex ga-2 flex-wrap align-center mb-2"
                >
                  <v-select
                    v-model="cell.name"
                    :items="columnNameOptions"
                    label="列"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 180px"
                  />
                  <v-select
                    v-model="cell.agg"
                    :items="summaryAggOptions"
                    item-title="title"
                    item-value="value"
                    label="方式"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 150px"
                  />
                  <v-text-field
                    v-if="cell.agg === 'expression'"
                    v-model="cell.expression"
                    label="表达式"
                    placeholder='sum("合格数") / sum("送检数")'
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                  <v-text-field
                    v-if="cell.agg === 'text'"
                    v-model="cell.text"
                    label="文本"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                  <v-btn
                    icon="mdi-delete-outline"
                    size="small"
                    variant="text"
                    color="error"
                    @click="form.summaryCells.splice(idx, 1)"
                  />
                </div>
                <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addSummaryCell">
                  添加汇总列
                </v-btn>
                <div class="text-caption rs-muted mt-2">
                  汇总行在排序和行数限制之后插入，不占数据行的名额；没有单独配置的数字列默认求和，
                  <strong>表达式列按同一表达式用各列的合计值重算</strong>（例如合格率 = 合格数合计 / 总数合计，
                  而不是把每行的比率相加）。需要其它行为时，给该列单独选聚合方式 / 表达式 / 文本即可。
                </div>
              </template>
            </div>

            <div class="rs-form-section">
              <div class="rs-form-section-title">关联（可选，可加多个）</div>
              <div v-for="(join, idx) in form.joins" :key="idx" class="mb-3">
                <div class="d-flex ga-2 flex-wrap align-center mb-2">
                  <v-select
                    v-model="join.kind"
                    :items="sourceKindOptions"
                    item-title="title"
                    item-value="value"
                    label="类型"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 110px"
                    @update:model-value="onJoinKindChange(join)"
                  />
                  <v-select
                    v-model="join.sourceId"
                    :items="sourceOptions(join.kind)"
                    item-title="name"
                    item-value="id"
                    label="关联来源"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                    @update:model-value="onJoinSourceChange(join)"
                  />
                  <v-text-field
                    v-model="join.alias"
                    label="别名（留空用来源 ID）"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 160px"
                  />
                  <v-select
                    v-model="join.type"
                    :items="joinTypeOptions"
                    item-title="title"
                    item-value="value"
                    label="关联方式"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 130px"
                  />
                  <v-btn icon="mdi-delete-outline" size="small" variant="text" color="error" @click="form.joins.splice(idx, 1)" />
                </div>
                <div class="d-flex ga-2 flex-wrap align-center">
                  <v-combobox
                    v-model="join.left"
                    :items="baseColumns"
                    label="主来源字段"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                  <span class="text-caption rs-muted">=</span>
                  <v-combobox
                    v-model="join.right"
                    :items="join._columns || []"
                    label="关联来源字段"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                </div>
              </div>
              <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addJoin">添加关联</v-btn>
              <div class="text-caption rs-muted mt-2">
                主来源和关联来源都可以是<strong>数据源</strong>或已保存的<strong>表格</strong>；按字段等值连接。
                内连接只保留两边都匹配的行，左连接保留主来源全部行。关联来源的键若不唯一，结果行会变多（预览会提示）。
              </div>
            </div>
          </template>

          <template v-else>
            <div class="rs-form-section">
              <div class="rs-form-section-title">选择数据源（SQL 中可引用）</div>
              <div class="text-caption rs-muted mb-2">
                勾选后即可在 SQL 里按 ID 引用，例如 <code>SELECT * FROM "ds_devices"</code>。
              </div>
              <div class="d-flex flex-wrap ga-4">
                <v-checkbox
                  v-for="d in datasources"
                  :key="d.id"
                  v-model="form.sourceIds"
                  :value="d.id"
                  density="compact"
                  hide-details
                >
                  <template #label>
                    <span>{{ d.name }}</span>
                    <code class="text-caption ml-2 text-medium-emphasis">{{ d.id }}</code>
                  </template>
                </v-checkbox>
              </div>
            </div>
            <ParamPicker class="mb-2" :parameters="allParameters" :project="form.project" @insert="(token) => (form.sql = (form.sql || '') + token)" />
            <v-textarea
              v-model="form.sql"
              label="SQL"
              variant="outlined"
              rows="6"
              placeholder='SELECT ... FROM "ds_xxx" ...'
            />
          </template>

          <div class="rs-form-section">
            <div class="rs-form-section-title">快照对比（可选）</div>
            <div class="rs-form-grid">
              <v-select
                v-model="form.compareMode"
                :items="compareModes"
                label="对比方式"
                density="compact"
                variant="outlined"
                hide-details
                class="mb-2"
              />
              <v-text-field
                v-model="form.compareKey"
                label="对齐键（默认分组字段）"
                density="compact"
                variant="outlined"
                hide-details
                class="mb-2"
              />
            </div>
            <div v-if="form.compareMode" class="d-flex ga-2 flex-wrap align-center">
              <v-text-field
                v-if="form.compareMode !== 'yoy'"
                v-model="form.compareSuffix"
                label="上一期列后缀"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <v-text-field
                v-if="form.compareMode !== 'prev'"
                v-model="form.compareYoySuffix"
                label="同比列后缀"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <v-checkbox
                v-model="form.compareAppendMissing"
                label="追加仅上期存在的行"
                density="compact"
                hide-details
              />
            </div>
            <div v-if="form.compareMode" class="text-caption rs-muted mt-2">
              生成时按对齐键读取最近一次快照中的同名表格，追加「_上期」/「_同比」列；变化量可用表达式列计算，例如
              <code>[送检数] - [送检数_上期]</code>。
            </div>
          </div>

          <div class="mt-4 d-flex align-center gap-2 flex-wrap">
            <v-btn variant="outlined" prepend-icon="mdi-play-outline" :loading="draftPreviewLoading" @click="previewDraft">
              预览当前草稿
            </v-btn>
            <span class="text-caption rs-muted">预览仅显示前 50 行，不会保存。</span>
          </div>
          <v-alert v-if="draftPreviewError" type="error" variant="tonal" class="mt-3">
            <div style="white-space: pre-wrap; word-break: break-word">{{ draftPreviewError }}</div>
          </v-alert>
          <div v-if="draftPreviewData" class="mt-3">
            <div class="rs-count mb-2">
              草稿预览：前 <b>{{ (draftPreviewData.rows || []).length }}</b> 行，共
              <b>{{ draftPreviewData.totalRows ?? 0 }}</b> 行
            </div>
            <div style="overflow: auto; max-height: 320px">
              <v-table density="compact">
                <thead>
                  <tr>
                    <th v-for="(c, i) in draftPreviewData.columns || []" :key="i">
                      {{ typeof c === 'object' && c ? c.name || c.columnName || JSON.stringify(c) : c }}
                    </th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(row, ri) in draftPreviewData.displayRows || draftPreviewData.rows || []" :key="ri">
                    <td v-for="(cell, ci) in row" :key="ci">{{ cell }}</td>
                  </tr>
                </tbody>
              </v-table>
            </div>
            <v-alert
              v-if="draftPreviewData.warnings && draftPreviewData.warnings.length"
              type="warning"
              variant="tonal"
              class="mt-2"
            >
              <div v-for="(w, i) in draftPreviewData.warnings" :key="i" style="white-space: pre-wrap; word-break: break-word">{{ w }}</div>
            </v-alert>
          </div>

          <v-alert v-if="modalError" type="error" variant="tonal" class="mt-3">
            <div style="white-space: pre-wrap; word-break: break-word">{{ modalError }}</div>
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="modalOpen = false">取消</v-btn>
          <v-btn color="primary" :loading="saving" prepend-icon="mdi-content-save-outline" @click="save">保存</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <!-- 列的条件着色 -->
    <v-dialog v-model="colorOpen" max-width="520">
      <v-card>
        <v-card-title>条件着色 · {{ colorForm.columnName || '未命名列' }}</v-card-title>
        <v-card-text>
          <v-select
            v-model="colorForm.preset"
            :items="colorPresets"
            item-title="title"
            item-value="value"
            label="着色规则"
            density="compact"
            variant="outlined"
            class="mb-3"
          />

          <div v-if="colorForm.preset === 'rank-top' || colorForm.preset === 'rank-bottom' || colorForm.preset === 'rank-both'" class="d-flex ga-2 align-center flex-wrap mb-3">
            <v-text-field
              v-model.number="colorForm.count"
              type="number"
              min="1"
              max="50"
              label="名次数量 N"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 140px"
            />
            <span class="text-caption rs-muted">例如 N=3 就是「前三名」</span>
          </div>

          <div v-if="colorForm.preset === 'above' || colorForm.preset === 'below'" class="d-flex ga-2 align-center flex-wrap mb-3">
            <v-text-field
              v-model.number="colorForm.value"
              type="number"
              :label="colorForm.preset === 'above' ? '大于该值标红' : '小于该值标绿'"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 200px"
            />
          </div>

          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-select
              v-if="colorForm.preset !== 'none'"
              v-model="colorForm.color"
              :items="colorOptions"
              label="颜色"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 180px"
            >
              <template #selection="{ item }">
                <span class="rs-swatch" :style="{ background: '#' + (item.raw?.value || 'FF0000') }" />
                {{ item.raw?.title || item.title }}
              </template>
            </v-select>
            <v-select
              v-if="colorForm.preset === 'rank-both'"
              v-model="colorForm.secondColor"
              :items="colorOptions"
              label="后半段颜色"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 180px"
            >
              <template #selection="{ item }">
                <span class="rs-swatch" :style="{ background: '#' + (item.raw?.value || '00B050') }" />
                {{ item.raw?.title || item.title }}
              </template>
            </v-select>
          </div>

          <v-alert type="info" variant="tonal" density="compact" class="mt-3">
            {{ colorRuleHint }}
          </v-alert>
          <div class="text-caption rs-muted mt-2">
            模板单元格里写的 <code>color:</code> / <code>rank:</code> 会覆盖这里的同名规则；
            两者不冲突时同时生效（例如列里设「前 3 名红」，标签里只管「低于 50 绿」）。
          </div>
        </v-card-text>
        <v-card-actions>
          <v-btn v-if="colorForm.preset !== 'none'" variant="text" @click="clearColorRule">清除</v-btn>
          <v-spacer />
          <v-btn variant="text" @click="colorOpen = false">取消</v-btn>
          <v-btn color="primary" @click="applyColorRule">确定</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <FolderMoveDialog
      v-model="folderDialog"
      kind="table"
      :item="folderTarget"
      :folders="folderOptions"
      @moved="load"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { useProjectFilter } from '../lib/projectFilter'
import { foldersFor, inFolder, loadFolders, useFolderFilter } from '../lib/folders'
import FolderMoveDialog from '../components/FolderMoveDialog.vue'
import ParamPicker from '../components/ParamPicker.vue'

const loading = ref(true)
const error = ref('')
const tables = ref<any[]>([])
const allParameters = ref<any[]>([])
const datasources = ref<any[]>([])
const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()
const { folderFilter } = useFolderFilter()

const folderDialog = ref(false)
const folderTarget = ref<any>(null)
const folderOptions = computed(() => foldersFor('table', projectFilter.value))

function askFolder(item: any) {
  folderTarget.value = item
  folderDialog.value = true
}
const keyword = ref('')

function tableType(t: any) {
  return t.sql ? 'SQL' : t.groupBy ? '分组' : '明细'
}

function tableTypeColor(t: any) {
  return t.sql ? 'blue' : t.groupBy ? 'orange' : 'teal'
}


const filteredTables = computed(() => {
  let items = tables.value
  if (projectFilter.value !== '全部项目') {
    items = items.filter((t) => (t.project || '默认项目') === projectFilter.value)
  }
  if (folderFilter.value && folderFilter.value !== '全部分组') {
    items = items.filter((t) => inFolder(t, folderFilter.value))
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((t) =>
      [t.name, t.id, t.description, t.project].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return items
})

const modalOpen = ref(false)
const editing = ref(false)
const editingVersion = ref(0)
const saving = ref(false)
const modalError = ref('')
const mode = ref<'structured' | 'sql'>('structured')

const compareModes = [
  { title: '不对比', value: '' },
  { title: '对比上一期', value: 'prev' },
  { title: '对比去年同期', value: 'yoy' },
  { title: '两者都对比', value: 'both' },
]

// 数字/日期显示格式：可选常见写法，也可以直接输入（如 0.000、¥#,##0）。
const formatOptions = [
  { title: '默认 #,##0.##', value: '#,##0.##' },
  { title: '整数 #,##0', value: '#,##0' },
  { title: '两位小数 #,##0.00', value: '#,##0.00' },
  { title: '无千分位 0', value: '0' },
  { title: '无千分位小数 0.##', value: '0.##' },
  { title: '百分比 0.0%', value: '0.0%' },
  { title: '百分比两位 0.00%', value: '0.00%' },
  { title: '日期 yyyy-MM-dd', value: 'yyyy-MM-dd' },
  { title: '中文日期 yyyy年M月d日', value: 'yyyy年M月d日' },
]
const draftPreviewLoading = ref(false)
const draftPreviewError = ref('')
const draftPreviewData = ref<any>(null)

const previewOpen = ref(false)
/// Table definition behind the current preview (saved or draft), used for export.
const previewTable = ref<any>(null)
const exporting = ref(false)
const previewLoading = ref(false)
const previewError = ref('')
const previewTitle = ref('')
const previewData = ref<any>(null)

const form = ref<any>({
  id: '',
  name: '',
  project: '默认项目',
  sourceId: '',
  sourceKind: 'datasource',
  groupBy: '',
  orderBy: '',
  descending: false,
  limit: null as number | null,
  columns: [] as any[],
  summaryEnabled: false,
  summaryPosition: 'bottom',
  summaryLabel: '合计',
  summaryLabelColumn: '',
  summaryBold: true,
  summaryCells: [] as any[],
  joins: [] as any[],
  sql: '',
  sourceIds: [] as string[],
  description: '',
  compareMode: '',
  compareKey: '',
  compareSuffix: '_上期',
  compareYoySuffix: '_同比',
  compareAppendMissing: true,
  numberFormat: '',
})
/// Columns of the base source, offered as the left side of a join.
const baseColumns = ref<string[]>([])

const columnKindOptions = [
  { title: '明细列', value: 'field' },
  { title: '聚合列', value: 'agg' },
  { title: '表达式', value: 'expression' },
]

const summaryPositionOptions = [
  { title: '表末', value: 'bottom' },
  { title: '表首', value: 'top' },
]

const summaryAggOptions = [
  { title: '求和', value: 'sum' },
  { title: '计数', value: 'count' },
  { title: '去重计数', value: 'countDistinct' },
  { title: '平均', value: 'avg' },
  { title: '最小', value: 'min' },
  { title: '最大', value: 'max' },
  { title: '表达式', value: 'expression' },
  { title: '文本', value: 'text' },
  { title: '不汇总', value: 'none' },
]

/// Output column names, offered by the summary-row editor.
const columnNameOptions = computed(() => {
  const names = (form.value.columns || [])
    .map((column: any) => (column?.name || '').trim())
    .filter(Boolean)
  const group = (form.value.groupBy || '').trim()
  if (group) names.unshift(group.slice(group.lastIndexOf('.') + 1))
  return Array.from(new Set(names))
})

function addSummaryCell() {
  form.value.summaryCells.push({ name: columnNameOptions.value[0] || '', agg: 'sum', expression: '', text: '' })
}

const sourceKindOptions = [
  { title: '数据源', value: 'datasource' },
  { title: '表格', value: 'table' },
]

const joinTypeOptions = [
  { title: '内连接', value: 'inner' },
  { title: '左连接', value: 'left' },
  { title: '右连接', value: 'right' },
  { title: '全连接', value: 'full' },
]

function sourceOptions(kind: string) {
  return kind === 'table' ? tables.value : datasources.value
}

function stripAlias(field: any): string {
  const text = String(field ?? '').trim()
  const dot = text.indexOf('.')
  return dot > 0 ? text.slice(dot + 1).trim() : text
}

/// Stored joins use "alias.field" pairs; the form edits one visible pair and keeps extras.
function toJoinRows(joins: any[]): any[] {
  return (joins || []).map((join: any) => {
    const pairs = Array.isArray(join?.on) ? join.on.filter((p: any) => p) : []
    const first = pairs[0] || {}
    return {
      kind: join?.kind === 'table' ? 'table' : 'datasource',
      sourceId: join?.sourceId || '',
      alias: join?.alias || '',
      type: join?.type || 'inner',
      left: stripAlias(first.left),
      right: stripAlias(first.right),
      extraOn: pairs.slice(1),
      _columns: [] as string[],
    }
  })
}

async function fetchColumns(kind: string, id: string): Promise<string[]> {
  if (!id) return []
  try {
    const res = await apiFetch<any>('/api/sources/columns', {
      method: 'POST',
      body: JSON.stringify({ kind, id }),
    })
    return (res.columns || []).map((c: any) => c.name).filter(Boolean)
  } catch {
    return []
  }
}

async function refreshBaseColumns() {
  baseColumns.value = await fetchColumns(form.value.sourceKind, form.value.sourceId)
}

async function refreshJoinColumns(join: any) {
  join._columns = await fetchColumns(join.kind, join.sourceId)
}

function addJoin() {
  form.value.joins.push({
    kind: 'datasource',
    sourceId: '',
    alias: '',
    type: 'left',
    left: '',
    right: '',
    extraOn: [],
    _columns: [],
  })
}

function onBaseSourceChange() {
  void refreshBaseColumns()
}

function onJoinKindChange(join: any) {
  join.sourceId = ''
  join._columns = []
  join.left = ''
  join.right = ''
}

function onJoinSourceChange(join: any) {
  if (!join.alias) join.alias = join.sourceId || ''
  void refreshJoinColumns(join)
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const s = await apiFetch<any>('/api/state')
    tables.value = s.tables || []
    datasources.value = s.datasources || []
    allParameters.value = s.parameters || []
    setProjectNames([
      ...(s.projects || []).map((project: any) => project?.name ?? project),
      ...(s.tables || []).map((table: any) => table.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || '加载失败'
  } finally {
    loading.value = false
  }
  void loadFolders()
}

function openNew() {
  editing.value = false
  editingVersion.value = 0
  modalError.value = ''
  mode.value = 'structured'
  draftPreviewError.value = ''
  draftPreviewData.value = null
  form.value = {
    id: '',
    name: '',
    project: projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目',
    sourceId: datasources.value[0]?.id || '',
    sourceKind: 'datasource',
    groupBy: '',
    orderBy: '',
    descending: false,
    limit: null,
    columns: [],
    summaryEnabled: false,
    summaryPosition: 'bottom',
    summaryLabel: '合计',
    summaryLabelColumn: '',
    summaryBold: true,
    summaryCells: [],
    joins: [],
    sql: '',
    sourceIds: [],
    description: '',
    compareMode: '',
    compareKey: '',
    compareSuffix: '_上期',
    compareYoySuffix: '_同比',
    compareAppendMissing: true,
    numberFormat: '',
  }
  baseColumns.value = []
  void refreshBaseColumns()
  modalOpen.value = true
}

function openEdit(t: any) {
  editing.value = true
  editingVersion.value = Number(t.version) || 0
  modalError.value = ''
  mode.value = t.sql ? 'sql' : 'structured'
  draftPreviewError.value = ''
  draftPreviewData.value = null
  form.value = {
    id: t.id || '',
    name: t.name || '',
    project: t.project || '默认项目',
    sourceId: t.sourceId || '',
    sourceKind: t.sourceKind === 'table' ? 'table' : 'datasource',
    groupBy: t.groupBy || '',
    orderBy: t.orderBy || '',
    descending: !!t.descending,
    limit: t.limit ?? null,
    columns: Array.isArray(t.columns) ? JSON.parse(JSON.stringify(t.columns)) : [],
    summaryEnabled: !!t.summaryRow,
    summaryPosition: t.summaryRow?.position === 'top' ? 'top' : 'bottom',
    summaryLabel: t.summaryRow?.label || '合计',
    summaryLabelColumn: t.summaryRow?.labelColumn || '',
    summaryBold: t.summaryRow?.style !== 'normal',
    summaryCells: Array.isArray(t.summaryRow?.columns)
      ? t.summaryRow.columns.map((cell: any) => ({
          name: cell.name || '',
          agg: cell.expression ? 'expression' : cell.text ? 'text' : (cell.agg || 'sum'),
          expression: cell.expression || '',
          text: cell.text || '',
        }))
      : [],
    joins: toJoinRows(Array.isArray(t.joins) ? JSON.parse(JSON.stringify(t.joins)) : []),
    sql: t.sql || '',
    sourceIds: Array.isArray(t.sourceIds) ? [...t.sourceIds] : [],
    description: t.description || '',
    compareMode: t.compareMode || '',
    compareKey: t.compareKey || '',
    compareSuffix: t.compareSuffix || '_上期',
    compareYoySuffix: t.compareYoySuffix || '_同比',
    compareAppendMissing: t.compareAppendMissing !== false,
    numberFormat: t.numberFormat || '',
  }
  baseColumns.value = []
  void refreshBaseColumns()
  for (const join of form.value.joins) void refreshJoinColumns(join)
  modalOpen.value = true
}

// ---------------------------------------------------------------- 列的条件着色

const colorOpen = ref(false)
const colorIndex = ref(-1)
const colorForm = ref({
  columnName: '',
  preset: 'none',
  count: 3,
  value: 0,
  color: 'FF0000',
  secondColor: '00B050',
})

const colorPresets = [
  { title: '不设着色', value: 'none' },
  { title: '前三名标红（排名前 N 名）', value: 'rank-top' },
  { title: '后三名标绿（排名后 N 名）', value: 'rank-bottom' },
  { title: '前 N 名红 + 后 N 名绿', value: 'rank-both' },
  { title: '大于阈值标红', value: 'above' },
  { title: '小于阈值标绿', value: 'below' },
]

const colorOptions = [
  { title: '红色', value: 'FF0000' },
  { title: '绿色', value: '00B050' },
  { title: '蓝色', value: '0070C0' },
  { title: '橙色', value: 'ED7D31' },
  { title: '黄色', value: 'FFC000' },
  { title: '紫色', value: '7030A0' },
  { title: '灰色', value: '808080' },
  { title: '黑色', value: '000000' },
]

const colorRuleHint = computed(() => {
  const form = colorForm.value
  const count = Math.max(1, Number(form.count) || 3)
  switch (form.preset) {
    case 'rank-top': return `本列数值最大的 ${count} 行显示为所选颜色（并列一起算，汇总行不参与）。`
    case 'rank-bottom': return `本列数值最小的 ${count} 行显示为所选颜色（并列一起算，汇总行不参与）。`
    case 'rank-both': return `前 ${count} 名显示为主色，后 ${count} 名显示为第二色。`
    case 'above': return `数值大于 ${form.value} 的单元格显示为所选颜色。`
    case 'below': return `数值小于 ${form.value} 的单元格显示为所选颜色。`
    default: return '不配置时，模板里写的 color: / rank: 标签仍然生效。'
  }
})

function hasColorRule(column: any) {
  const preset = column?.colorRule?.preset
  return !!preset && preset !== 'none'
}

function colorRuleLabel(column: any) {
  const rule = column?.colorRule
  if (!rule || rule.preset === 'none') return '条件着色'
  const count = Math.max(1, Number(rule.count) || 3)
  if (rule.preset === 'rank-top') return `前 ${count} 名标色（点击修改）`
  if (rule.preset === 'rank-bottom') return `后 ${count} 名标色（点击修改）`
  if (rule.preset === 'rank-both') return `前 ${count} / 后 ${count} 名标色（点击修改）`
  if (rule.preset === 'above') return `大于 ${rule.value} 标色（点击修改）`
  return `小于 ${rule.value} 标色（点击修改）`
}

function openColorRule(index: number) {
  const column = form.value.columns[index]
  if (!column) return
  const rule = column.colorRule || {}
  colorIndex.value = index
  colorForm.value = {
    columnName: column.name || '',
    preset: rule.preset || 'none',
    count: rule.count || 3,
    value: rule.value ?? 0,
    color: rule.color || 'FF0000',
    secondColor: rule.secondColor || '00B050',
  }
  colorOpen.value = true
}

function applyColorRule() {
  const column = form.value.columns[colorIndex.value]
  if (!column) return
  column.colorRule = colorForm.value.preset === 'none'
    ? null
    : {
        preset: colorForm.value.preset,
        count: Number(colorForm.value.count) || 3,
        value: Number(colorForm.value.value) || 0,
        color: colorForm.value.color,
        secondColor: colorForm.value.secondColor,
      }
  colorOpen.value = false
}

function clearColorRule() {
  const column = form.value.columns[colorIndex.value]
  if (column) column.colorRule = null
  colorOpen.value = false
}

function addColumn() {
  form.value.columns.push({
    name: '',
    kind: 'field',
    field: '',
    agg: '',
    expression: '',
    format: null,
    filters: [],
  })
}

/// Moves a column definition up (-1) or down (+1); output order follows the list order.
function moveColumn(index: number, delta: number) {
  const columns = form.value.columns
  const target = index + delta
  if (index < 0 || index >= columns.length || target < 0 || target >= columns.length) return
  const [column] = columns.splice(index, 1)
  columns.splice(target, 0, column)
}

function formatText(value: any): string | null {
  if (value === null || value === undefined) return null
  const text = typeof value === 'string' ? value : String(value?.value ?? value?.title ?? '')
  return text.trim() || null
}

function buildTablePayload() {
  const baseAlias = form.value.sourceId || ''
  const joins = (form.value.joins || [])
    .filter((join: any) => join && join.sourceId)
    .map((join: any) => {
      const alias = (join.alias || '').trim() || join.sourceId
      const on = [
        { left: `${baseAlias}.${join.left || ''}`, right: `${alias}.${join.right || ''}` },
        ...(Array.isArray(join.extraOn) ? join.extraOn : []),
      ]
      return {
        kind: join.kind === 'table' ? 'table' : 'datasource',
        sourceId: join.sourceId,
        alias,
        type: join.type || 'inner',
        on,
      }
    })
  return {
    id: editing.value ? form.value.id : form.value.id?.trim() || 'tbl_draft',
    version: editingVersion.value,
    name: form.value.name?.trim() || '草稿',
    project: (form.value.project || '默认项目').trim(),
    description: form.value.description?.trim() || '',
    sourceId: form.value.sourceId || null,
    sourceKind: form.value.sourceKind === 'table' ? 'table' : 'datasource',
    summaryRow: form.value.summaryEnabled
      ? {
          position: form.value.summaryPosition === 'top' ? 'top' : 'bottom',
          label: (form.value.summaryLabel || '合计').trim() || '合计',
          labelColumn: (form.value.summaryLabelColumn || '').trim() || null,
          style: form.value.summaryBold === false ? 'normal' : 'bold',
          columns: (form.value.summaryCells || [])
            .filter((cell: any) => (cell?.name || '').trim())
            .map((cell: any) => ({
              name: cell.name.trim(),
              agg: cell.agg === 'expression' || cell.agg === 'text' || cell.agg === 'none' ? null : cell.agg || 'sum',
              expression: cell.agg === 'expression' ? (cell.expression || '').trim() || null : null,
              text: cell.agg === 'text' ? (cell.text || '').trim() || null : null,
            })),
        }
      : null,
    joins,
    groupBy: form.value.groupBy?.trim() || null,
    columns: (form.value.columns || []).map((c: any) => ({ ...c, format: formatText(c.format) })),
    filters: [],
    orderBy: form.value.orderBy?.trim() || null,
    descending: !!form.value.descending,
    limit: form.value.limit ? Number(form.value.limit) : null,
    sql: mode.value === 'sql' ? form.value.sql?.trim() || null : null,
    sourceIds: mode.value === 'sql' ? form.value.sourceIds || [] : [],
    compareMode: form.value.compareMode || null,
    compareKey: form.value.compareKey?.trim() || null,
    compareSuffix: form.value.compareSuffix || '_上期',
    compareYoySuffix: form.value.compareYoySuffix || '_同比',
    compareAppendMissing: form.value.compareAppendMissing !== false,
    numberFormat: formatText(form.value.numberFormat),
  }
}

async function previewDraft() {
  draftPreviewError.value = ''
  draftPreviewData.value = null
  try {
    const payload = buildTablePayload()
    draftPreviewLoading.value = true
    const res = await apiFetch<any>('/api/tables/test', {
      method: 'POST',
      body: JSON.stringify({ table: payload, params: {} }),
    })
    draftPreviewData.value = res
  } catch (e: any) {
    draftPreviewError.value = e?.message || '预览失败'
  } finally {
    draftPreviewLoading.value = false
  }
}

async function save() {
  modalError.value = ''
  if (!form.value.name?.trim()) {
    modalError.value = '请填写名称'
    return
  }
  if (!editing.value && !/^[A-Za-z0-9_-]{1,64}$/.test(form.value.id || '')) {
    modalError.value = 'ID 只能包含字母、数字、下划线和短横线'
    return
  }
  if (form.value.summaryEnabled) {
    for (let i = 0; i < (form.value.summaryCells || []).length; i += 1) {
      const cell = form.value.summaryCells[i]
      if (!(cell.name || '').trim()) {
        modalError.value = `第 ${i + 1} 个汇总列需要选择列`
        return
      }
      if (cell.agg === 'expression' && !(cell.expression || '').trim()) {
        modalError.value = `第 ${i + 1} 个汇总列缺少表达式`
        return
      }
    }
  }
  if (mode.value === 'structured') {
    if (!form.value.sourceId) {
      modalError.value = '请选择主来源'
      return
    }
    for (let i = 0; i < (form.value.joins || []).length; i += 1) {
      const join = form.value.joins[i]
      if (!join.sourceId) {
        modalError.value = `第 ${i + 1} 个关联需要选择来源`
        return
      }
      if (!join.left || !join.right) {
        modalError.value = `第 ${i + 1} 个关联需要选择关联字段`
        return
      }
    }
  }
  let payload: any
  try {
    payload = buildTablePayload()
  } catch (e: any) {
    modalError.value = e?.message || '校验失败'
    return
  }
  if (!editing.value) payload.id = form.value.id.trim()
  saving.value = true
  try {
    await apiFetch('/api/tables', { method: 'POST', body: JSON.stringify(payload) })
    modalOpen.value = false
    await load()
  } catch (e: any) {
    modalError.value = e?.message || '保存失败'
  } finally {
    saving.value = false
  }
}

async function exportPreview(format: 'xlsx' | 'csv') {
  if (!previewTable.value) {
    alert('没有可导出的表格')
    return
  }
  exporting.value = true
  try {
    const res = await fetch('/api/tables/export', {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ table: previewTable.value, params: {}, format }),
    })
    if (!res.ok) {
      let message = `导出失败: ${res.status}`
      try {
        const data = await res.json()
        if (data && data.error) message = data.error
      } catch {
        // keep the status message
      }
      throw new Error(message)
    }

    const disposition = res.headers.get('Content-Disposition') || ''
    const match = /filename\*=UTF-8''([^;]+)/i.exec(disposition) || /filename="?([^";]+)"?/i.exec(disposition)
    const name = match ? decodeURIComponent(match[1]) : `export.${format}`

    const blob = await res.blob()
    const href = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = href
    link.download = name
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(href), 1000)
  } catch (e: any) {
    alert(e?.message || '导出失败')
  } finally {
    exporting.value = false
  }
}

async function preview(t: any) {
  previewTable.value = t
  previewTitle.value = t && typeof t === 'object' ? t.name || t.id || '表格' : String(t || '表格')
  previewOpen.value = true
  previewLoading.value = true
  previewError.value = ''
  previewData.value = null
  try {
    const res = await apiFetch<any>('/api/tables/test', {
      method: 'POST',
      body: JSON.stringify({ table: t, params: {} }),
    })
    previewData.value = res
  } catch (e: any) {
    previewError.value = e?.message || '预览失败'
  } finally {
    previewLoading.value = false
  }
}

async function remove(t: any) {
  if (!confirm(`删除表格「${t.name}」？`)) return
  try {
    await apiFetch(`/api/tables/${encodeURIComponent(t.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || '删除失败')
  }
}

onMounted(load)
</script>

<style scoped>
.preview-scroll {
  overflow: auto;
  max-height: 62vh;
}

.preview-table {
  min-width: max-content;
}

.preview-table th,
.preview-table td {
  white-space: nowrap;
}

.rs-swatch {
  display: inline-block;
  width: 14px;
  height: 14px;
  border-radius: 3px;
  border: 1px solid rgba(var(--rs-black-rgb), 0.15);
  margin-right: 8px;
  vertical-align: -2px;
}
</style>
