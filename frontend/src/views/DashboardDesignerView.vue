<template>
  <div class="designer" :class="{ 'is-preview': preview, 'toolbar-hidden': preview && toolbarHidden }">
    <v-progress-linear v-if="loading" indeterminate color="primary" class="designer-loading" />

    <!-- Preview only: a thin strip at the very top brings the toolbar back. -->
    <div
      v-if="preview && toolbarHidden"
      class="preview-edge"
      :title="$t('显示工具栏')"
      @mouseenter="showToolbar"
      @click="showToolbar"
    />

    <template v-if="dashboard">
      <div class="designer-toolbar" @mouseenter="keepToolbarVisible" @mouseleave="scheduleToolbarHide">
        <v-btn icon="mdi-arrow-left" variant="text" :title="$t('返回报告列表')" @click="goBack" />
        <div class="designer-title">
          <v-text-field
            v-if="!preview"
            v-model="dashboard.name"
            density="compact"
            variant="plain"
            hide-details
            class="name-field"
            @update:model-value="dirty = true"
          />
          <span v-else class="preview-name">{{ dashboard.name }}</span>
          <span class="designer-sub">{{ dashboard.project }} · {{ dashboard.width }}×{{ dashboard.height }}</span>
        </div>

        <v-chip
          v-if="crossFilter"
          size="small"
          closable
          variant="tonal"
          color="primary"
          class="cross-chip"
          :title="crossFilter.values.length > 1 ? $t('已选 {count} 项（Ctrl+点击可增减）', { count: crossFilter.values.length }) : $t('按住 Ctrl 点击可多选')"
          @click:close="clearCrossFilter"
        >
          {{ crossFilter.field }}{{ $t('：') }}{{ crossFilter.values.join($t('、')) }}
          <span v-if="crossFilter.values.length > 1">{{ $t('（{count} 项）', { count: crossFilter.values.length }) }}</span>
          <span v-if="!crossSourceOnThisCanvas" class="cross-chip-note">{{ $t('· 来自其它画布') }}</span>
        </v-chip>

        <div class="canvas-tabs">
          <button
            v-for="canvas in dashboard.canvases"
            :key="canvas.id"
            type="button"
            class="canvas-tab"
            :class="{ active: canvas.id === selectedCanvasId }"
            @click="selectCanvas(canvas.id)"
          >
            {{ canvas.name }}
            <span v-if="canvas.isStart" class="tab-star">{{ $t('起始') }}</span>
          </button>
          <button v-if="!preview" type="button" class="canvas-tab add" :title="$t('新增画布')" @click="addCanvas">＋</button>
        </div>

        <v-spacer />

        <v-btn
          class="header-icon-btn"
          variant="text"
          :icon="ui.isDark ? 'mdi-white-balance-sunny' : 'mdi-weather-night'"
          :ripple="false"
          :title="ui.isDark ? $t('切换到浅色模式') : $t('切换到深色模式')"
          :aria-label="ui.isDark ? $t('切换到浅色模式') : $t('切换到深色模式')"
          @click="ui.toggleDark"
        />
        <v-btn
          class="header-icon-btn"
          variant="text"
          icon="mdi-palette-outline"
          :ripple="false"
          :title="$t('主题设置')"
          :aria-label="$t('主题设置')"
          @click="ui.themeDrawer = true"
        />
        <LocaleSwitcher />
        <template v-if="!preview">
          <v-btn
            icon="mdi-undo"
            variant="text"
            :disabled="!canUndo"
            :title="$t('撤销 (Ctrl+Z)')"
            :aria-label="$t('撤销')"
            @click="undo"
          />
          <v-btn
            icon="mdi-redo"
            variant="text"
            :disabled="!canRedo"
            :title="$t('重做 (Ctrl+Shift+Z / Ctrl+Y)')"
            :aria-label="$t('重做')"
            @click="redo"
          />
        </template>
        <v-btn v-if="!preview" variant="text" prepend-icon="mdi-eye-outline" @click="togglePreview">{{ $t('预览') }}</v-btn>
        <v-btn v-else color="primary" variant="tonal" prepend-icon="mdi-pencil-outline" @click="togglePreview">{{ $t('退出预览') }}</v-btn>
        <v-btn
          v-if="preview"
          variant="text"
          icon="mdi-chevron-up"
          :title="$t('隐藏工具栏（鼠标移到顶部边缘可重新显示）')"
          @click="hideToolbar"
        />
        <v-btn v-if="!preview" color="primary" :loading="saving" prepend-icon="mdi-content-save-outline" @click="save()">{{ $t('保存') }}</v-btn>
        <v-menu location="bottom end">
          <template #activator="{ props }">
            <v-btn v-bind="props" variant="outlined" prepend-icon="mdi-download-outline" :loading="exporting">{{ $t('导出') }}</v-btn>
          </template>
          <v-list density="compact">
            <v-list-item @click="exportFile('html', false)">
              <v-list-item-title>{{ $t('当前画布（HTML）') }}</v-list-item-title>
              <v-list-item-subtitle>{{ $t('单页离线查看') }}</v-list-item-subtitle>
            </v-list-item>
            <v-list-item @click="exportFile('html', true)">
              <v-list-item-title>{{ $t('全部画布（HTML）') }}</v-list-item-title>
              <v-list-item-subtitle>{{ $t('带画布导航的多页文件') }}</v-list-item-subtitle>
            </v-list-item>
            <v-list-item @click="exportFile('png', false)">
              <v-list-item-title>{{ $t('当前画布（PNG）') }}</v-list-item-title>
              <v-list-item-subtitle>{{ $t('2 倍分辨率，需要服务器有 Chromium / Edge') }}</v-list-item-subtitle>
            </v-list-item>
            <v-list-item @click="exportFile('pdf', false)">
              <v-list-item-title>{{ $t('当前画布（PDF）') }}</v-list-item-title>
              <v-list-item-subtitle>{{ $t('需要服务器有 Chromium / Edge') }}</v-list-item-subtitle>
            </v-list-item>
          </v-list>
        </v-menu>
      </div>

      <div class="designer-body">
        <aside v-if="!preview" class="pa-panel">
          <div class="panel-title">{{ $t('添加卡片') }}</div>
          <button v-for="item in cardTypes" :key="item.type" type="button" class="palette-btn" @click="addCard(item.type)">
            <v-icon :icon="item.icon" size="20" />
            <span>{{ item.title }}</span>
          </button>

          <div class="panel-title">{{ $t('排版') }}</div>
          <v-btn
            class="layout-btn"
            size="small"
            color="primary"
            variant="tonal"
            block
            prepend-icon="mdi-auto-fix"
            :loading="arranging"
            @click="autoArrange"
          >{{ $t('自动排版') }}</v-btn>
          <div class="panel-hint">{{ $t('按 12 栏网格把当前画布卡片重新排成整齐的行列，保留原有上下阅读顺序；可撤销。') }}</div>

          <div class="panel-title">{{ $t('对齐与分布') }}</div>
          <div class="align-grid">
            <v-btn
              v-for="item in alignButtons"
              :key="item.mode"
              :icon="item.icon"
              size="small"
              variant="tonal"
              :disabled="selectedIds.length < 2"
              :title="item.title"
              :aria-label="item.title"
              @click="applyAlign(item.mode)"
            />
            <v-btn
              v-for="item in distributeButtons"
              :key="item.axis"
              :icon="item.icon"
              size="small"
              variant="tonal"
              :disabled="selectedIds.length < 3"
              :title="item.title"
              :aria-label="item.title"
              @click="applyDistribute(item.axis)"
            />
          </div>
          <div class="panel-hint">{{ $t('按住 Ctrl 点击卡片可多选：2 张以上可对齐，3 张以上可等距分布。') }}</div>
          <div class="panel-hint"> {{ $t('拖动卡片移动位置，拖动四角缩放。数字卡片绑定标量度量值，图表卡片绑定序列度量值。') }} </div>
          <div class="panel-hint"> {{ $t('画布缩放：') }}{{ Math.round(scale * 100) }}%
            <v-btn size="x-small" variant="text" @click="fitCanvas">{{ $t('适应窗口') }}</v-btn>
          </div>
        </aside>

        <div ref="workspaceRef" class="designer-workspace" @pointerdown.self="selectCard('')">
          <div
            class="canvas-stage"
            :style="{
              width: rulerOffset + dashboard.width * scale + 'px',
              height: rulerOffset + dashboard.height * scale + 'px',
            }"
          >
            <template v-if="!preview && showRulers">
              <div class="ruler-corner" :style="{ width: rulerOffset + 'px', height: rulerOffset + 'px' }" />
              <div
                class="ruler ruler-top"
                :style="{ left: rulerOffset + 'px', width: dashboard.width * scale + 'px', height: rulerOffset + 'px' }"
                :title="$t('按住拖动到画布创建纵向辅助线')"
                @pointerdown.stop.prevent="beginRulerGuide($event, 'vertical')"
              >
                <svg :width="dashboard.width * scale" :height="rulerOffset" aria-hidden="true">
                  <g v-for="tick in horizontalTicks" :key="tick.value">
                    <line :x1="tick.pos" :y1="tick.major ? 8 : 13" :x2="tick.pos" :y2="rulerOffset" />
                    <text v-if="tick.major" :x="tick.pos + 2" y="9">{{ tick.value }}</text>
                  </g>
                </svg>
              </div>
              <div
                class="ruler ruler-left"
                :style="{ top: rulerOffset + 'px', height: dashboard.height * scale + 'px', width: rulerOffset + 'px' }"
                :title="$t('按住拖动到画布创建横向辅助线')"
                @pointerdown.stop.prevent="beginRulerGuide($event, 'horizontal')"
              >
                <svg :width="rulerOffset" :height="dashboard.height * scale" aria-hidden="true">
                  <g v-for="tick in verticalTicks" :key="tick.value">
                    <line :x1="tick.major ? 8 : 13" :y1="tick.pos" :x2="rulerOffset" :y2="tick.pos" />
                    <text v-if="tick.major" x="2" :y="tick.pos - 3">{{ tick.value }}</text>
                  </g>
                </svg>
              </div>
            </template>

            <div
              class="canvas-frame"
              :style="{
                left: rulerOffset + 'px',
                top: rulerOffset + 'px',
                width: dashboard.width * scale + 'px',
                height: dashboard.height * scale + 'px',
              }"
            >
              <div ref="canvasRef" class="canvas" :style="canvasStyle" @pointerdown.self="selectCard('')">
                <div
                  v-for="card in currentCanvas?.cards || []"
                  :key="card.id"
                  class="canvas-card"
                  :class="{
                    selected: isCardSelected(card) && !preview,
                    linked: preview && card.linkCanvasId,
                  }"
                  :style="cardBoxStyle(card)"
                  @pointerdown.stop="beginDrag($event, card)"
                  @click.stop="onCardClick(card, $event)"
                >
                  <DashCard
                    :card="card"
                    :data="cardData[card.id]"
                    :preview="preview"
                    :loading="!!cardLoading[card.id]"
                    :param-value="paramValue(card)"
                    @update:param="(value: string) => setParam(card, value)"
                    @select="(payload) => onCrossSelect(card, payload)"
                  />

                  <div v-if="!preview && card.id === selectedCardId" class="handles">
                    <span
                      v-for="dir in handles"
                      :key="dir"
                      :class="['handle', dir]"
                      @pointerdown.stop.prevent="beginDrag($event, card, dir)"
                    />
                  </div>
                </div>
              </div>

              <div v-if="!preview && showGuides && (dashboard.guides || []).length" class="guides-layer">
                <div
                  v-for="guide in dashboard.guides"
                  :key="guide.id"
                  class="guide-line"
                  :class="[guide.orientation, { active: guide.id === activeGuideId }]"
                  :style="guideStyle(guide)"
                  :title="$t('拖动调整位置，双击删除辅助线')"
                  @pointerdown.stop.prevent="beginGuideDrag($event, guide)"
                  @dblclick.stop="removeGuide(guide.id)"
                />
              </div>
            </div>
          </div>

          <div v-if="!preview && !(currentCanvas?.cards || []).length" class="canvas-empty"> {{ $t('从左侧添加卡片开始设计') }} </div>
        </div>

        <aside v-if="!preview" class="props-panel">
          <div class="props-header">
            <span class="props-heading">{{ selectedCard ? $t('卡片设置') : $t('画布设置') }}</span>
            <v-menu v-model="propsHelpOpen" location="bottom end" offset="6" :close-on-content-click="false">
              <template #activator="{ props: menuProps }">
                <v-btn
                  v-bind="menuProps"
                  class="props-help-btn"
                  variant="text"
                  size="small"
                  icon="mdi-help-circle-outline"
                  :title="$t('填写说明')"
                  :aria-label="$t('填写说明')"
                />
              </template>
              <v-card class="props-help-card" width="380">
                <v-card-title class="props-help-title">
                  {{ $t('填写说明') }}
                  <v-btn icon="mdi-close" variant="text" size="small" :aria-label="$t('关闭')" @click="propsHelpOpen = false" />
                </v-card-title>
                <v-card-text class="props-help-body">
                  <div class="props-help-section">{{ $t('画布设置') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('画布名称用于顶部画布标签；勾选「设为起始画布」后，打开报告默认显示这张画布。') }}</li>
                    <li>{{ $t('项目决定报告归属；画布单位可选 px 或 mm，宽高、标尺、卡片坐标和辅助线坐标都按当前单位显示和输入（底层仍按 96 DPI 像素保存）。') }}</li>
                    <li>{{ $t('纸张预设按真实毫米尺寸换算（A4 210×297 mm、A3 297×420 mm、B5 176×250 mm 等），选择后会同时调整画布宽高；也可以直接输入自定义宽高。') }}</li>
                    <li>{{ $t('画布大小与背景对整份报告生效；卡片坐标相对画布左上角。背景模式可按主题 / 主色 / 自定义设置。') }}</li>
                    <li>{{ $t('标尺与辅助线：显示开关控制画布上方/左侧标尺和辅助线是否显示；可从标尺拖入画布创建辅助线，也可以点「纵向 / 横向辅助线」添加。辅助线可输入精确坐标、拖动调整，双击删除；拖动卡片或调整尺寸时会吸附到辅助线。预览和导出不显示标尺与辅助线。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('卡片设置') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('拖动卡片移动位置，拖动四角缩放；也可以在这里精确填写 X / Y / 宽 / 高。') }}</li>
                    <li>{{ $t('标题与标题对齐作用于卡片顶部标题；数字卡片的「对齐」作用于数值和单位。') }}</li>
                    <li>{{ $t('「点击跳转到画布」设置后，预览和导出中点击该卡片会切换到目标画布。') }}</li>
                    <li>{{ $t('外观对整张卡片生效：背景模式 / 背景色、边框模式（跟随主题 / 主题色 / 自定义） / 边框颜色、文字颜色模式 / 文字颜色、字体、圆角、阴影、透明背景、内边距。复制、置顶、置底、删除操作也在这里。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('数字卡片') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('数字卡片：绑定一个标量度量值，可设置数字格式、前缀、后缀、数值字号和内容对齐。') }}</li>
                    <li>{{ $t('响应联动字段（可选）：填了字段后，点击其它图表上的该分类时，这张数字卡会只统计该分类的数据。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('图表卡片') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('图表卡片：数据来源可选「度量值」或「表格」。度量值需要带分组字段；柱状图 / 折线图 / 面积图 / 横向柱状图支持多选最多 12 个分组序列度量值，分类取并集，缺少的分类按 0 补齐；只选一个时保持单系列。') }}</li>
                    <li>{{ $t('表格数据源：柱状图 / 横向柱状图 / 折线图 / 面积图 / 饼图 / 环形图可选分类列和一个或多个数值列（每个数值列一个系列），不选列时自动取第一个文本列和第一个数值列；数值列必须是数字类型。') }}</li>
                    <li>{{ $t('散点图 / 气泡图：X、Y 列必须是数值列；未选列时自动取表格前两个数值列，气泡图再取一个数值列作大小，取不到则使用固定半径。') }}</li>
                    <li>{{ $t('热力图需要三列：分类列（横轴）、行 / 系列列（纵轴）、数值列；同一组「行 × 列」会求和。') }}</li>
                    <li>{{ $t('数值格式（可留空）控制数值标签格式；显示数值勾选后绘制数值标签。X 轴跳过标签数：0 显示全部，N 表示每显示 1 个标签后跳过 N 个再显示，适用于柱状图 / 折线图 / 面积图 / 瀑布图 / 热力图，只影响标签不减少数据。') }}</li>
                    <li>{{ $t('图例：可设置是否显示、位置（自动 / 顶部 / 右侧 / 底部 / 左侧）和距边框距离；位置「自动」沿用图表默认规则。') }}</li>
                    <li>{{ $t('图例距边框：使用 l/t/r/b + 数值（左 / 上 / 右 / 下），例如 l20,t10,r20,b15，也支持 l20-t10、空格或分号分隔；数值范围 0–2000 px，未写的边沿用默认距离（6 px）。') }}</li>
                    <div v-if="legendOffsetsSummary" class="props-help-current">{{ legendOffsetsSummary }}</div>
                    <li>{{ $t('主色跟随主题色时使用当前主题主色；取消勾选后可为第一个系列选择自定义主色。多系列图（柱状 / 横向柱状 / 折线 / 面积）还可以在「后续系列颜色」中为每个后续系列单独设置颜色。') }}</li>
                    <li>{{ $t('折线图和面积图可勾选「拟合成曲线（平滑折线）」，使用平滑曲线连接数据点。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('表格卡片') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('表格卡片：选择数据表格并设置起始行、最大行数；未选择「表格布局」时可设置字号、冻结前几列、单元格对齐和要显示的列。') }}</li>
                    <li>{{ $t('表格布局：可选在「表格布局」中设计好的多级表头 / 合并单元格 / 分组小计布局；选择后表格卡片按该布局渲染，并仍按起始行与最大行数分页。') }}</li>
                    <li>{{ $t('表格跨页显示时，可以把同一个表格卡片放到不同的画布，每页设置不同起始行：例如每页最大 10 行，第一页起始行 1，第二页起始行 11，第二页就会从第 11 行数据开始显示。合计行始终按表格定义的「表首 / 表尾」固定显示在每一页。') }}</li>
                    <li>{{ $t('宽表向右滚动时，前 N 列保持可见；列宽在表格定义里设置。隐藏的列不会渲染，也不参与横向滚动和冻结列偏移。选择表格并加载数据后可以勾选要显示的列。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('文本卡片') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('文本卡片：填写文本内容，可设置字号、对齐、加粗和斜体。') }}</li>
                    <li>{{ $t('占位符：在文本里写') }} <code v-pre>{{key}}</code>{{ $t('，下面给每个 key 绑定一个标量度量值；也可以添加占位符后点击「插入到文本」。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('图像卡片') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('图像卡片：上传 PNG / JPG / GIF / WEBP（≤ 12 MB），可设置裁剪填满或完整显示。') }}</li>
                  </ul>

                  <div class="props-help-section">{{ $t('参数输入卡片') }}</div>
                  <ul class="props-help-list">
                    <li>{{ $t('参数输入卡片：选择项目参数并设置显示标签、控件类型、下拉选项（逗号分隔）和默认值。') }}</li>
                    <li>{{ $t('在数据源 / 度量值 / 表格的 SQL 或筛选里写') }} <code v-pre>{{p:参数名}}</code>{{ $t('，这里输入的值会传给它们；数字不加引号、其它按字符串处理。枚举下拉默认包含「全部」，未填默认值时按「全部」处理。') }}</li>
                  </ul>
                </v-card-text>
              </v-card>
            </v-menu>
          </div>
          <div class="props-scroll">
            <template v-if="selectedCard">
              <div class="prop-type">{{ typeLabel(selectedCard.type) }}</div>

              <v-text-field
                v-model="selectedCard.title"
                :label="$t('标题')"
                density="compact"
                variant="outlined"
                hide-details
                class="prop-field"
                @update:model-value="touchCard"
              />
              <v-select
                v-model="selectedCard.titleAlign"
                :items="alignOptions"
                :label="$t('标题对齐')"
                density="compact"
                variant="outlined"
                hide-details
                class="prop-field"
                @update:model-value="markDirty"
              />

              <div class="prop-grid">
                <v-text-field
                  :model-value="displayLength(selectedCard.x, canvasUnit)"
                  type="number"
                  :label="'X (' + canvasUnit + ')'"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="(value) => setCardLength(selectedCard, 'x', value)"
                  @change="clampCard(selectedCard)"
                />
                <v-text-field
                  :model-value="displayLength(selectedCard.y, canvasUnit)"
                  type="number"
                  :label="'Y (' + canvasUnit + ')'"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="(value) => setCardLength(selectedCard, 'y', value)"
                  @change="clampCard(selectedCard)"
                />
                <v-text-field
                  :model-value="displayLength(selectedCard.w, canvasUnit)"
                  type="number"
                  :label="$t('宽') + ' (' + canvasUnit + ')'"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="(value) => setCardLength(selectedCard, 'w', value)"
                  @change="clampCard(selectedCard)"
                />
                <v-text-field
                  :model-value="displayLength(selectedCard.h, canvasUnit)"
                  type="number"
                  :label="$t('高') + ' (' + canvasUnit + ')'"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="(value) => setCardLength(selectedCard, 'h', value)"
                  @change="clampCard(selectedCard)"
                />
              </div>

              <v-select
                v-model="selectedCard.linkCanvasId"
                :items="linkOptions"
                :label="$t('点击跳转到画布')"
                density="compact"
                variant="outlined"
                hide-details
                clearable
                class="prop-field"
                @update:model-value="markDirty"
              />

              <template v-if="selectedCard.type === 'metric'">
                <v-select
                  v-model="selectedCard.metricId"
                  :items="scalarMetricOptions"
                  :label="$t('度量值（标量）')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="prop-field"
                  @update:model-value="touchCardData"
                />
                <v-text-field v-model="selectedCard.format" :label="$t('格式（可留空）')" placeholder="0.00%" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="touchCardData" />
                <div class="prop-grid">
                  <v-text-field v-model="selectedCard.prefix" :label="$t('前缀')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                  <v-text-field v-model="selectedCard.suffix" :label="$t('后缀')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                </div>
                <v-combobox
                  v-model="selectedCard.filterColumn"
                  :items="metricColumnOptions"
                  :label="$t('响应联动字段（可选）')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  clearable
                  class="prop-field"
                  @update:model-value="markDirty"
                />
                <v-text-field v-model.number="selectedCard.valueSize" type="number" :label="$t('数值字号')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
                <v-select v-model="selectedCard.align" :items="alignOptions" :label="$t('对齐')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              </template>

              <template v-else-if="selectedCard.type === 'chart'">
                <v-select v-model="selectedCard.chartType" :items="chartTypeOptions" :label="$t('图表类型')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="onChartTypeChange" />

                <template v-if="isPointChart">
                  <v-select
                    v-model="selectedCard.tableId"
                    :items="tableOptions"
                    :label="$t('数据表格（X / Y 从此表取）')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    @update:model-value="touchCardData"
                  />
                  <div class="prop-grid">
                    <v-combobox
                      v-model="selectedCard.xColumn"
                      :items="pointColumnOptions"
                      :label="$t('X 列（数值）')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      clearable
                      @update:model-value="touchCardData"
                    />
                    <v-combobox
                      v-model="selectedCard.yColumn"
                      :items="pointColumnOptions"
                      :label="$t('Y 列（数值）')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      clearable
                      @update:model-value="touchCardData"
                    />
                  </div>
                  <div class="prop-grid">
                    <v-combobox
                      v-if="isBubbleChart"
                      v-model="selectedCard.sizeColumn"
                      :items="pointColumnOptions"
                      :label="$t('气泡大小列')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      clearable
                      @update:model-value="touchCardData"
                    />
                    <v-combobox
                      v-model="selectedCard.labelColumn"
                      :items="pointColumnOptions"
                      :label="$t('标签列（可选）')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      clearable
                      @update:model-value="touchCardData"
                    />
                  </div>
                </template>

                <template v-else>
                  <v-btn-toggle
                    v-if="!isHeatmapChart"
                    v-model="chartSource"
                    mandatory
                    divided
                    density="compact"
                    class="mb-2"
                    @update:model-value="onChartSourceChange"
                  >
                    <v-btn value="metric" size="small">{{ $t('度量值') }}</v-btn>
                    <v-btn value="table" size="small">{{ $t('表格') }}</v-btn>
                  </v-btn-toggle>

                  <template v-if="chartSource === 'metric'">
                    <v-select
                      v-if="supportsMultiSeries"
                      :model-value="selectedMetricIds"
                      :items="seriesMetricOptions"
                      :label="$t('度量值（可多选多个系列）')"
                      multiple
                      chips
                      closable-chips
                      density="compact"
                      variant="outlined"
                      hide-details
                      class="prop-field"
                      @update:model-value="setMetricIds"
                    />
                    <v-select
                      v-else
                      :model-value="selectedMetricId"
                      :items="metricOptions"
                      :label="$t('度量值（分组序列）')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      class="prop-field"
                      @update:model-value="setMetricId"
                    />
                  </template>

                  <template v-else>
                    <v-select
                      v-model="selectedCard.tableId"
                      :items="tableOptions"
                      :label="$t('数据表格')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      class="prop-field"
                      @update:model-value="touchCardData"
                    />
                    <div v-if="isHeatmapChart" class="prop-grid">
                      <v-combobox
                        v-model="selectedCard.seriesColumn"
                        :items="pointColumnOptions"
                        :label="$t('行 / 系列列（Y 轴）')"
                        density="compact"
                        variant="outlined"
                        hide-details
                        clearable
                        @update:model-value="touchCardData"
                      />
                    </div>
                    <template v-if="supportsMultiSeries">
                      <v-combobox
                        v-model="selectedCard.categoryColumn"
                        :items="pointColumnOptions"
                        :label="$t('分类列（X 轴）')"
                        density="compact"
                        variant="outlined"
                        hide-details
                        clearable
                        class="prop-field"
                        @update:model-value="touchCardData"
                      />
                      <v-select
                        :model-value="selectedValueColumns"
                        :items="pointColumnOptions"
                        :label="$t('数值列（可多选多个系列）')"
                        multiple
                        chips
                        closable-chips
                        density="compact"
                        variant="outlined"
                        hide-details
                        class="prop-field"
                        @update:model-value="setValueColumns"
                      />
                    </template>
                    <template v-else>
                      <div class="prop-grid">
                        <v-combobox
                          v-model="selectedCard.categoryColumn"
                          :items="pointColumnOptions"
                          :label="$t('分类列（X 轴）')"
                          density="compact"
                          variant="outlined"
                          hide-details
                          clearable
                          @update:model-value="touchCardData"
                        />
                        <v-combobox
                          :model-value="selectedValueColumn"
                          :items="pointColumnOptions"
                          :label="$t('数值列（Y 轴）')"
                          density="compact"
                          variant="outlined"
                          hide-details
                          clearable
                          @update:model-value="setValueColumn"
                        />
                      </div>
                    </template>
                  </template>
                </template>

                <v-checkbox
                  v-if="chartSupports('smoothLine', isLineLikeChart)"
                  v-model="selectedCard.smoothLine"
                  :label="$t('拟合成曲线（平滑折线）')"
                  density="compact"
                  hide-details
                  class="prop-field"
                  @update:model-value="markDirty"
                />
                <v-text-field v-model="selectedCard.format" :label="$t('数值格式（可留空）')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="touchCardData" />
                <div class="prop-grid">
                  <v-checkbox v-if="chartSupports('legend', !isPointChart)" v-model="selectedCard.showLegend" :label="$t('图例')" density="compact" hide-details @update:model-value="markDirty" />
                  <v-checkbox v-if="chartSupports('showValues', true)" v-model="selectedCard.showValues" :label="$t('显示数值')" density="compact" hide-details @update:model-value="markDirty" />
                </div>
                <template v-if="chartSupports('legend', !isPointChart) && selectedCard.showLegend !== false">
                  <v-select
                    v-model="selectedCard.legendPosition"
                    :items="legendPositionOptions"
                    :label="$t('图例位置')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    @update:model-value="markDirty"
                  />
                  <v-text-field
                    v-model="selectedCard.legendOffsetSpec"
                    :label="$t('图例距边框（l/t/r/b + 数值）')"
                    :placeholder="legendOffsetPlaceholder"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    @update:model-value="markDirty"
                  />
                </template>
                <v-text-field
                  v-if="hasCategoryXAxis && chartSupports('xAxisSkip', true)"
                  :model-value="selectedCard.xAxisSkip ?? 0"
                  type="number"
                  min="0"
                  max="999"
                  :label="$t('X 轴跳过标签数（0=全部）')"
                  density="compact"
                  variant="outlined"
                  class="prop-field"
                  @update:model-value="setXAxisSkip"
                />
                <v-checkbox v-model="chartFollowsTheme" :label="$t('主色跟随主题色')" density="compact" hide-details class="prop-field" />
                <v-text-field v-model="selectedCard.chartColor" type="color" :label="$t('自定义主色')" :disabled="chartFollowsTheme" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
                <template v-if="chartSupports('color', true) && supportsMultiSeries && seriesColorRows.length">
                  <div class="prop-title">{{ $t('后续系列颜色') }}</div>
                  <div v-for="row in seriesColorRows" :key="row.index" class="series-color-row">
                    <span class="series-color-label">{{ row.name }}</span>
                    <v-text-field
                      :model-value="seriesColorValue(row.index)"
                      type="color"
                      density="compact"
                      variant="outlined"
                      hide-details
                      class="series-color-input"
                      @update:model-value="(value) => setSeriesColor(row.index, value)"
                    />
                  </div>
                </template>
              </template>

              <template v-else-if="selectedCard.type === 'table'">
                <v-select
                  v-model="selectedCard.tableId"
                  :items="tableOptions"
                  :label="$t('表格')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="prop-field"
                  @update:model-value="touchCardData"
                />
                <v-select
                  v-model="selectedCard.tableLayoutId"
                  :items="tableLayoutOptions"
                  :label="$t('表格布局')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="prop-field"
                  @update:model-value="touchCardData"
                />
                <div class="prop-grid">
                  <v-text-field
                    v-model.number="selectedCard.startRow"
                    type="number"
                    min="1"
                    step="1"
                    :label="$t('起始行（从 1 开始）')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    @update:model-value="touchCardData"
                    @change="normalizeStartRow"
                  />
                  <v-text-field v-model.number="selectedCard.maxRows" type="number" :label="$t('最大行数')" density="compact" variant="outlined" hide-details @update:model-value="touchCardData" />
                </div>
                <template v-if="!selectedCard.tableLayoutId">
                  <v-text-field v-model.number="selectedCard.fontSize" type="number" :label="$t('字号')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
                  <v-select
                    v-model="selectedCard.freezeColumns"
                    :items="freezeOptions"
                    :label="$t('冻结前几列')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    @update:model-value="markDirty"
                  />
                  <v-select
                    v-model="selectedCard.cellAlign"
                    :items="alignOptions"
                    :label="$t('单元格对齐')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    @update:model-value="markDirty"
                  />
                  <div class="prop-title">{{ $t('显示列') }}</div>
                  <div v-if="tableCardColumns.length" class="column-checks mb-2">
                    <v-checkbox
                      v-for="column in tableCardColumns"
                      :key="column"
                      :model-value="isTableColumnVisible(column)"
                      :label="column"
                      density="compact"
                      hide-details
                      @update:model-value="(checked) => setTableColumnVisible(column, !!checked)"
                    />
                  </div>
                </template>
              </template>

              <template v-else-if="selectedCard.type === 'text'">
                <v-textarea v-model="selectedCard.text" :label="$t('文本内容')" density="compact" variant="outlined" rows="5" class="prop-field" @update:model-value="markDirty" />
                <div class="prop-grid">
                  <v-text-field v-model.number="selectedCard.fontSize" type="number" :label="$t('字号')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                  <v-select v-model="selectedCard.align" :items="alignOptions" :label="$t('对齐')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                </div>
                <div class="prop-grid">
                  <v-checkbox v-model="selectedCard.bold" :label="$t('加粗')" density="compact" hide-details @update:model-value="markDirty" />
                  <v-checkbox v-model="selectedCard.italic" :label="$t('斜体')" density="compact" hide-details @update:model-value="markDirty" />
                </div>

                <div class="prop-title">{{ $t('占位符') }}</div>
                <div v-for="(ph, i) in selectedCard.placeholders || []" :key="i" class="placeholder-row">
                  <v-text-field v-model="ph.key" label="key" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                  <v-select v-model="ph.metricId" :items="scalarMetricOptions" :label="$t('度量值')" density="compact" variant="outlined" hide-details @update:model-value="touchCardData" />
                  <v-text-field v-model="ph.format" :label="$t('格式')" density="compact" variant="outlined" hide-details @update:model-value="touchCardData" />
                  <v-btn icon="mdi-close" size="x-small" variant="text" :title="$t('删除占位符')" @click="removePlaceholder(i)" />
                </div>
                <div class="d-flex ga-2 mt-2">
                  <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addPlaceholder">{{ $t('添加占位符') }}</v-btn>
                  <v-btn size="small" variant="text" prepend-icon="mdi-format-text" :disabled="!(selectedCard.placeholders || []).length" @click="insertPlaceholderTokens">{{ $t('插入到文本') }}</v-btn>
                </div>
              </template>

              <template v-else-if="selectedCard.type === 'image'">
                <input ref="imageInput" type="file" accept="image/png,image/jpeg,image/gif,image/webp" hidden @change="onImageSelected" />
                <div class="image-preview">
                  <img v-if="selectedCard.imageName" :src="imageUrl(selectedCard.imageName)" alt="" />
                  <div v-else class="image-empty">{{ $t('未选择图片') }}</div>
                </div>
                <div class="d-flex ga-2 mt-2">
                  <v-btn size="small" variant="outlined" prepend-icon="mdi-upload" :loading="uploading" @click="pickImage">{{ $t('上传图片') }}</v-btn>
                  <v-btn v-if="selectedCard.imageName" size="small" variant="text" color="error" @click="selectedCard.imageName = null; markDirty()">{{ $t('移除') }}</v-btn>
                </div>
                <v-select v-model="selectedCard.fit" :items="fitOptions" :label="$t('填充方式')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              </template>

              <template v-else-if="selectedCard.type === 'param'">
                <v-select
                  :items="projectParameterNames"
                  :model-value="selectedCard.paramName || null"
                  :label="$t('参数（来自项目参数定义）')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  clearable
                  class="prop-field"
                  @update:model-value="pickParameter"
                />
                <v-text-field v-model="selectedCard.paramLabel" :label="$t('显示标签')" :placeholder="$t('统计月份')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
                <v-select
                  v-model="selectedCard.paramInput"
                  :items="paramInputOptions"
                  item-title="title"
                  item-value="value"
                  :label="$t('控件类型')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="prop-field"
                  @update:model-value="markDirty"
                />
                <v-text-field
                  v-if="selectedCard.paramInput === 'select'"
                  :model-value="(selectedCard.paramOptions || []).join(',')"
                  :label="$t('下拉选项（逗号分隔）')"
                  placeholder="2026-09,2026-10,2026-11"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="prop-field"
                  @update:model-value="(value) => setParamOptions(value)"
                />
                <v-text-field v-model="selectedParamDefault" :label="$t('默认值（可留空）')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              </template>

              <div class="prop-title">{{ $t('外观（图表 / 文字 / 表格通用）') }}</div>
              <v-select
                v-model="selectedBackgroundMode"
                :items="colorModeOptions"
                :label="$t('背景模式')"
                density="compact"
                variant="outlined"
                hide-details
                class="prop-field"
              />
              <v-text-field v-model="selectedCard.background" type="color" :label="$t('背景色')" :disabled="selectedCard.transparent || selectedBackgroundMode !== 'custom'" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              <v-select
                v-model="selectedBorderMode"
                :items="colorModeOptions"
                :label="$t('边框模式')"
                density="compact"
                variant="outlined"
                hide-details
                class="prop-field"
              />
              <v-text-field v-model="selectedCard.borderColor" type="color" :label="$t('边框颜色')" :disabled="selectedBorderMode !== 'custom'" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              <v-select
                v-model="selectedTextColorMode"
                :items="colorModeOptions"
                :label="$t('文字颜色模式')"
                density="compact"
                variant="outlined"
                hide-details
                class="prop-field"
              />
              <div class="prop-grid">
                <v-text-field v-model="selectedCard.color" type="color" :label="$t('文字颜色')" :disabled="selectedTextColorMode !== 'custom'" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                <v-select v-model="selectedCard.fontFamily" :items="fontFamilyOptions" item-title="title" item-value="value" :label="$t('字体')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
              </div>
              <div class="prop-grid">
                <v-text-field v-model.number="selectedCard.cornerRadius" type="number" :label="$t('圆角')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
                <v-checkbox v-model="selectedCard.shadow" :label="$t('阴影')" density="compact" hide-details @update:model-value="markDirty" />
              </div>
              <div class="prop-grid">
                <v-checkbox v-model="selectedCard.transparent" :label="$t('透明背景')" density="compact" hide-details @update:model-value="markDirty" />
                <v-text-field v-model.number="selectedCard.padding" type="number" min="0" max="64" :label="$t('内边距')" density="compact" variant="outlined" hide-details @update:model-value="markDirty" />
              </div>

              <div class="prop-actions">
                <v-btn size="small" variant="text" prepend-icon="mdi-content-copy" @click="duplicateSelected">{{ $t('复制') }}</v-btn>
                <v-btn size="small" variant="text" prepend-icon="mdi-arrow-up-bold-box-outline" @click="moveLayer(1)">{{ $t('置顶') }}</v-btn>
                <v-btn size="small" variant="text" prepend-icon="mdi-arrow-down-bold-box-outline" @click="moveLayer(-1)">{{ $t('置底') }}</v-btn>
                <v-btn size="small" variant="text" color="error" prepend-icon="mdi-delete-outline" @click="removeSelected">{{ $t('删除') }}</v-btn>
              </div>
            </template>

            <template v-else>
              <v-text-field v-model="currentCanvas.name" :label="$t('画布名称')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              <v-checkbox v-model="currentCanvas.isStart" :label="$t('设为起始画布')" density="compact" hide-details @update:model-value="setStartCanvas(currentCanvas)" />
              <div class="prop-title">{{ $t('报告设置') }}</div>
              <v-text-field v-model="dashboard.project" :label="$t('项目')" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />
              <v-select v-model="canvasUnit" :items="unitOptions" :label="$t('画布单位')" density="compact" variant="outlined" hide-details class="prop-field" />
              <v-select v-model="paperPreset" :items="paperPresetOptions" :label="$t('纸张预设')" density="compact" variant="outlined" hide-details class="prop-field" />
              <div class="prop-grid">
                <v-text-field
                  :model-value="displayLength(dashboard.width, canvasUnit)"
                  type="number"
                  :label="$t('宽度') + ' (' + canvasUnit + ')'"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="(value) => setCanvasLength('width', value)"
                  @change="onSizeChange"
                />
                <v-text-field
                  :model-value="displayLength(dashboard.height, canvasUnit)"
                  type="number"
                  :label="$t('高度') + ' (' + canvasUnit + ')'"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="(value) => setCanvasLength('height', value)"
                  @change="onSizeChange"
                />
              </div>
              <v-select v-model="canvasBackgroundMode" :items="colorModeOptions" :label="$t('画布背景模式')" density="compact" variant="outlined" hide-details class="prop-field" />
              <v-text-field v-model="dashboard.background" type="color" :label="$t('画布背景色')" :disabled="canvasBackgroundMode !== 'custom'" density="compact" variant="outlined" hide-details class="prop-field" @update:model-value="markDirty" />

              <div class="prop-title">{{ $t('报告主题令牌') }}</div>
              <div class="theme-presets">
                <v-chip
                  v-for="preset in themePresets"
                  :key="preset.key"
                  size="small"
                  variant="tonal"
                  :color="activeThemePreset === preset.key ? 'primary' : undefined"
                  @click="loadThemePreset(preset.key)"
                >{{ $t(preset.title) }}</v-chip>
              </div>
              <div class="panel-hint">{{ $t('预设只填入令牌；点「应用」后才写入卡片。未设置的颜色保持跟随应用主题。') }}</div>
              <div v-for="token in themeColorTokens" :key="token.key" class="theme-token-row">
                <span class="theme-token-label">{{ $t(token.label) }}</span>
                <input
                  class="theme-color-input"
                  type="color"
                  :value="dashboard.theme?.[token.key] || token.fallback"
                  :aria-label="$t(token.label)"
                  @input="setThemeColor(token.key, $event)"
                />
                <v-btn
                  icon="mdi-close"
                  size="x-small"
                  variant="text"
                  :disabled="!dashboard.theme?.[token.key]"
                  :title="$t('清除（跟随应用主题）')"
                  :aria-label="$t('清除（跟随应用主题）')"
                  @click="clearThemeColor(token.key)"
                />
              </div>
              <div class="prop-grid">
                <v-text-field
                  :model-value="themeRadiusValue"
                  type="number"
                  min="0"
                  max="48"
                  :label="$t('统一圆角')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="setThemeRadius"
                />
                <v-text-field
                  :model-value="themePaddingValue"
                  type="number"
                  min="0"
                  max="64"
                  :label="$t('统一内边距')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="setThemePadding"
                />
              </div>
              <div class="prop-grid">
                <v-select
                  :model-value="themeShadowValue"
                  :items="themeShadowOptions"
                  :label="$t('统一阴影')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  @update:model-value="setThemeShadow"
                />
              </div>
              <v-select
                :model-value="dashboard.theme?.fontFamily || ''"
                :items="fontFamilyOptions"
                item-title="title"
                item-value="value"
                :label="$t('统一字体')"
                density="compact"
                variant="outlined"
                hide-details
                class="prop-field"
                @update:model-value="setThemeFont"
              />
              <div class="d-flex ga-2 mb-2 flex-wrap">
                <v-btn
                  size="small"
                  variant="tonal"
                  :loading="applyingTheme === 'canvas'"
                  :disabled="!!applyingTheme"
                  @click="applyTheme('canvas')"
                >{{ $t('应用到当前画布') }}</v-btn>
                <v-btn
                  size="small"
                  color="primary"
                  variant="tonal"
                  :loading="applyingTheme === 'all'"
                  :disabled="!!applyingTheme"
                  @click="applyTheme('all')"
                >{{ $t('应用到整份报告') }}</v-btn>
              </div>
              <div class="panel-hint">{{ $t('应用会把令牌写入所选范围的卡片（颜色、圆角、阴影、字体、图表色序）；可用撤销恢复。画布底色只随「应用到整份报告」生效。') }}</div>

              <div class="prop-title">{{ $t('标尺与辅助线') }}</div>
              <div class="prop-grid">
                <v-checkbox v-model="showRulers" :label="$t('显示标尺')" density="compact" hide-details />
                <v-checkbox v-model="showGuides" :label="$t('显示辅助线')" density="compact" hide-details />
              </div>
              <div class="d-flex ga-2 mb-2">
                <v-btn size="small" variant="tonal" prepend-icon="mdi-plus" @click="addGuide('vertical')">{{ $t('纵向辅助线') }}</v-btn>
                <v-btn size="small" variant="tonal" prepend-icon="mdi-plus" @click="addGuide('horizontal')">{{ $t('横向辅助线') }}</v-btn>
              </div>
              <div v-if="dashboard.guides?.length" class="guide-list mb-2">
                <div v-for="guide in dashboard.guides" :key="guide.id" class="guide-row">
                  <span class="guide-kind">{{ guide.orientation === 'vertical' ? $t('纵向') : $t('横向') }}</span>
                  <v-text-field
                    :model-value="displayLength(guide.position, canvasUnit)"
                    type="number"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="guide-input"
                    @update:model-value="(value) => setGuidePosition(guide, value)"
                  />
                  <v-btn icon="mdi-delete-outline" size="x-small" variant="text" color="error" :title="$t('删除辅助线')" @click="removeGuide(guide.id)" />
                </div>
              </div>
              <v-btn
                v-if="dashboard.canvases.length > 1"
                size="small"
                variant="text"
                color="error"
                prepend-icon="mdi-delete-outline"
                @click="deleteCanvas"
              >{{ $t('删除当前画布') }}</v-btn>
            </template>
          </div>
        </aside>
      </div>
    </template>

    <v-snackbar v-model="snack" :timeout="2600" location="bottom">
      {{ snackText }}
      <template #actions>
        <v-btn variant="text" @click="snack = false">{{ $t('关闭') }}</v-btn>
      </template>
    </v-snackbar>

    <div v-if="exporting" class="export-mask">
      <div class="export-box">
        <v-progress-circular indeterminate color="primary" />
        <div>{{ $t('正在生成文件…') }}</div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { onBeforeRouteLeave, useRoute, useRouter } from 'vue-router'
import { apiFetch } from '../lib/api'
import DashCard from '../components/dashboard/DashCard.vue'
import LocaleSwitcher from '../components/LocaleSwitcher.vue'
import { locale, t } from '../i18n'
import { useUiStore } from '../stores/ui'
import { ALL_VALUE, parameterOptionTitle } from '../lib/parameters'
import {
  CUSTOM_PAPER_KEY,
  PAPER_PRESETS,
  PX_PER_MM,
  displayLength,
  findPaperPreset,
  findPaperPresetKey,
  parseLength,
  type LengthUnit,
} from '../lib/paperPresets'
import { LEGEND_OFFSET_MAX, resolveLegendOffsets } from '../lib/legendOffsets'
import { dependentParameterNames } from '../lib/parameterDeps'
import { alignCards, distributeCards, type AlignMode, type DistributeAxis } from '../lib/dashboardGeometry'
import { THEME_COLOR_TOKENS, THEME_PRESETS, emptyThemeTokens } from '../lib/dashboardTheme'
import {
  COLOR_MODE_OPTIONS,
  FONT_FAMILY_OPTIONS,
  DARK_CANVAS_BACKGROUND,
  DARK_CARD_BACKGROUND,
  DARK_CARD_BORDER,
  DARK_TEXT_COLOR,
  DEFAULT_CANVAS_BACKGROUND,
  DEFAULT_TEXT_COLOR,
  DEFAULT_CARD_BACKGROUND,
  DEFAULT_CARD_BORDER,
  cardBackgroundMode,
  cardBorderMode,
  cardTextColorMode,
  canvasBackgroundCss,
  dashboardBackgroundMode,
  isLegacyBorder,
  isLegacyCanvasBackground,
  isLegacyCardBackground,
  isLegacyTextColor,
  type ColorMode,
} from '../lib/dashboardStyle'

const route = useRoute()
const router = useRouter()
const ui = useUiStore()

const loading = ref(true)
const saving = ref(false)
const exporting = ref(false)
const uploading = ref(false)
const dashboard = ref<any>(null)
const state = ref<any>(null)
const selectedCanvasId = ref('')
const selectedCardId = ref('')
/// Extra cards picked with Ctrl/Cmd+click; the primary card stays in selectedCardId.
const extraSelectedIds = ref<string[]>([])
const preview = ref(route.query.preview === '1')
const propsHelpOpen = ref(false)
/// Preview only: hides the top toolbar so the canvas fills the screen.
const toolbarHidden = ref(false)
let toolbarTimer: ReturnType<typeof setTimeout> | null = null

function clearToolbarTimer() {
  if (toolbarTimer) {
    clearTimeout(toolbarTimer)
    toolbarTimer = null
  }
}

function hideToolbar() {
  clearToolbarTimer()
  toolbarHidden.value = true
}

function showToolbar() {
  clearToolbarTimer()
  toolbarHidden.value = false
}

function keepToolbarVisible() {
  clearToolbarTimer()
}

/// Leaves the toolbar visible for a moment, then hides it again (kiosk-style preview).
function scheduleToolbarHide() {
  if (!preview.value) return
  clearToolbarTimer()
  toolbarTimer = setTimeout(() => {
    toolbarTimer = null
    toolbarHidden.value = true
  }, 900)
}
const dirty = ref(false)
const cardData = ref<Record<string, any>>({})
const dataLoading = ref(false)
const workspaceRef = ref<HTMLElement | null>(null)
const canvasRef = ref<HTMLElement | null>(null)
const imageInput = ref<HTMLInputElement | null>(null)
const scale = ref(1)
const showRulers = ref(true)
const showGuides = ref(true)
const activeGuideId = ref('')
const RULER_SIZE = 24
const rulerOffset = computed(() => (!preview.value && showRulers.value ? RULER_SIZE : 0))
const snack = ref(false)
const snackText = ref('')

const handles = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w']

const cardTypes = computed(() => [
  { type: 'metric', title: t('数字卡片'), icon: 'mdi-numeric' },
  { type: 'chart', title: t('图表卡片'), icon: 'mdi-chart-bar' },
  { type: 'table', title: t('表格卡片'), icon: 'mdi-table' },
  { type: 'text', title: t('文本卡片'), icon: 'mdi-text-box-outline' },
  { type: 'image', title: t('图像卡片'), icon: 'mdi-image-outline' },
  { type: 'param', title: t('参数输入'), icon: 'mdi-form-textbox' },
])

/// Parameters of this dashboard's project — the only ones a card can bind to.
const projectParameterNames = computed(() =>
  (state.value?.parameters || [])
    .filter((parameter: any) => (parameter.project || '默认项目') === (dashboard.value?.project || '默认项目'))
    .map((parameter: any) => parameter.name),
)

function pickParameter(name: string | null) {
  const card = selectedCard.value
  if (!card) return
  if (!name) {
    card.paramName = null
    markDirty()
    return
  }
  const definition = (state.value?.parameters || []).find(
    (parameter: any) =>
      parameter.name === name &&
      (parameter.project || '默认项目') === (dashboard.value?.project || '默认项目'),
  )
  card.paramName = name
  if (definition) {
    card.paramLabel = definition.description || definition.name
    card.paramInput =
      definition.type === 'enum' ? 'select'
        : definition.type === 'number' ? 'number'
          : definition.type === 'bool' ? 'bool'
            : definition.type === 'date' ? 'date' : 'text'
    card.paramOptions = definition.options || []
    if (!card.paramDefault) {
      card.paramDefault = definition.defaultValue || (definition.type === 'enum' ? ALL_VALUE : '')
    }
  }
  markDirty()
}

const paramInputOptions = computed(() => [
  { title: t('文本输入'), value: 'text' },
  { title: t('下拉选择'), value: 'select' },
  { title: t('日期'), value: 'date' },
])

function setParamOptions(value: unknown) {
  const card = selectedCard.value
  if (!card) return
  card.paramOptions = String(value ?? '')
    .split(',')
    .map((item) => item.trim())
    .filter((item) => item.length > 0)
  markDirty()
}

type ChartTypeInfo = {
  id: string
  name: string
  category?: string
  description?: string
  aliases?: string[]
  dataShape?: string
  capabilities?: Record<string, boolean>
}

const chartRegistry = computed<ChartTypeInfo[]>(() => {
  const charts = state.value?.charts
  return Array.isArray(charts) ? (charts as ChartTypeInfo[]) : []
})

const chartTypeOptions = computed(() => {
  // The backend chart registry is the source of truth; the static list is the offline fallback.
  if (chartRegistry.value.length) {
    return chartRegistry.value.map((item) => ({ title: t(item.name), value: item.id }))
  }
  return [
    { title: t('柱状图'), value: 'bar' },
    { title: t('横向柱状图'), value: 'barh' },
    { title: t('折线图'), value: 'line' },
    { title: t('面积图'), value: 'area' },
    { title: t('饼图'), value: 'pie' },
    { title: t('环形图'), value: 'donut' },
    { title: t('散点图'), value: 'scatter' },
    { title: t('气泡图'), value: 'bubble' },
    { title: t('瀑布图'), value: 'waterfall' },
    { title: t('漏斗图'), value: 'funnel' },
    { title: t('仪表盘'), value: 'gauge' },
    { title: t('矩形树图'), value: 'treemap' },
    { title: t('热力图'), value: 'heatmap' },
  ]
})

const currentChartCaps = computed<Record<string, boolean> | null>(() => {
  const card = selectedCard.value
  if (!card || card.type !== 'chart') return null
  const found = chartRegistry.value.find((item) => item.id === (card.chartType || 'bar'))
  return found?.capabilities || null
})

function chartSupports(key: string, fallback: boolean): boolean {
  const caps = currentChartCaps.value
  return caps ? !!caps[key] : fallback
}
const freezeOptions = computed(() => [
  { title: t('不冻结'), value: 0 },
  { title: t('冻结第 1 列'), value: 1 },
  { title: t('冻结前 2 列'), value: 2 },
  { title: t('冻结前 3 列'), value: 3 },
  { title: t('冻结前 4 列'), value: 4 },
  { title: t('冻结前 5 列'), value: 5 },
])
const alignOptions = computed(() => [
  { title: t('左对齐'), value: 'left' },
  { title: t('居中'), value: 'center' },
  { title: t('右对齐'), value: 'right' },
])
const legendPositionOptions = computed(() => [
  { title: t('自动'), value: 'auto' },
  { title: t('顶部'), value: 'top' },
  { title: t('右侧'), value: 'right' },
  { title: t('底部'), value: 'bottom' },
  { title: t('左侧'), value: 'left' },
])

const legendOffsetPlaceholder = computed(() => {
  const raw = Number(selectedCard.value?.legendOffset ?? 6)
  const base = Math.round(Math.max(0, Math.min(LEGEND_OFFSET_MAX, Number.isFinite(raw) ? raw : 6)))
  return `l${base},t${base},r${base},b${base}`
})

const legendOffsetsSummary = computed(() => {
  const card = selectedCard.value
  if (!card) return ''
  const offsets = resolveLegendOffsets(card.legendOffsetSpec, card.legendOffset ?? 6)
  return t('当前边距：左 {l} · 上 {t} · 右 {r} · 下 {b} px', {
    l: offsets.left,
    t: offsets.top,
    r: offsets.right,
    b: offsets.bottom,
  })
})

/// Table-card columns available for the “show columns” checkboxes: prefer the live data
/// columns (includes grouped / compare columns), falling back to the table definition.
const tableCardColumns = computed<string[]>(() => {
  const card = selectedCard.value
  if (!card || card.type !== 'table') return []
  const live = cardData.value[card.id]?.table?.columns
  if (Array.isArray(live) && live.length) return live.map((name: any) => String(name))
  const definition = (state.value?.tables || []).find((item: any) => item?.id === card.tableId)
  if (!definition) return []
  const names = (definition.columns || [])
    .map((column: any) => (typeof column === 'string' ? column : column?.name))
    .filter(Boolean)
    .map(String)
  const group = String(definition.groupBy || '').trim()
  if (group) names.unshift(group.slice(group.lastIndexOf('.') + 1))
  return Array.from(new Set(names))
})

function isTableColumnVisible(column: string) {
  const hidden = selectedCard.value?.hiddenColumns || []
  return !hidden.some((name: any) => String(name).toLowerCase() === column.toLowerCase())
}

function setTableColumnVisible(column: string, visible: boolean) {
  const card = selectedCard.value
  if (!card) return
  const hidden = (card.hiddenColumns || []).map((name: any) => String(name)).filter(Boolean)
  const exists = hidden.some((name: string) => name.toLowerCase() === column.toLowerCase())
  if (visible && exists) {
    card.hiddenColumns = hidden.filter((name: string) => name.toLowerCase() !== column.toLowerCase())
  } else if (!visible && !exists) {
    card.hiddenColumns = [...hidden, column]
  }
  markDirty()
}
const fitOptions = computed(() => [
  { title: t('裁剪填满'), value: 'cover' },
  { title: t('完整显示'), value: 'contain' },
])
const colorModeOptions = computed(() => COLOR_MODE_OPTIONS.map((option) => ({ ...option, title: t(option.title) })))
const fontFamilyOptions = computed(() => FONT_FAMILY_OPTIONS.map((option) => ({ ...option, title: t(option.title) })))

const metricOptions = computed(() =>
  (state.value?.metrics || []).map((m: any) => ({ title: `${m.name}（${m.id}）`, value: m.id })),
)
const seriesMetricOptions = computed(() =>
  (state.value?.metrics || [])
    .filter((m: any) => String(m?.groupBy || '').trim().length > 0)
    .map((m: any) => ({ title: `${m.name}（${m.id}）`, value: m.id })),
)
const scalarMetricOptions = computed(() =>
  (state.value?.metrics || [])
    .filter((m: any) => !m.groupBy)
    .map((m: any) => ({ title: `${m.name}（${m.id}）`, value: m.id })),
)
const tableOptions = computed(() =>
  (state.value?.tables || []).map((t: any) => ({ title: `${t.name}（${t.id}）`, value: t.id })),
)
const tableLayoutOptions = computed(() => {
  const project = dashboard.value?.project || '默认项目'
  const layouts = (state.value?.tableLayouts || []).filter((layout: any) =>
    (layout.project || '默认项目') === project,
  )
  return [
    { title: t('默认表格（不使用布局）'), value: '' },
    ...layouts.map((layout: any) => ({ title: `${layout.name}（${layout.id}）`, value: layout.id })),
  ]
})
const linkOptions = computed(() =>
  (dashboard.value?.canvases || []).map((c: any) => ({ title: c.name, value: c.id })),
)

const currentCanvas = computed(() => {
  const list = dashboard.value?.canvases || []
  return list.find((c: any) => c.id === selectedCanvasId.value) || list[0] || null
})

const selectedCard = computed(() => {
  const cards = currentCanvas.value?.cards || []
  return cards.find((c: any) => c.id === selectedCardId.value) || null
})

/// Enum defaults display “All” while the dashboard still stores the API sentinel “全部”.
const selectedParamDefault = computed({
  get: () => parameterOptionTitle(selectedCard.value?.paramDefault || ''),
  set: (value: unknown) => {
    if (!selectedCard.value) return
    const text = String(value ?? '').trim()
    selectedCard.value.paramDefault = !text ? '' : (text === t('全部') ? ALL_VALUE : text)
  },
})

/// Scatter / bubble charts take their points from a table, not from a metric series.
const isPointChart = computed(() => {
  const card = selectedCard.value
  return card?.type === 'chart' && (card.chartType === 'scatter' || card.chartType === 'bubble')
})

const isBubbleChart = computed(() => isPointChart.value && selectedCard.value?.chartType === 'bubble')
const isHeatmapChart = computed(() => selectedCard.value?.chartType === 'heatmap')
const multiSeriesChartTypes = new Set(['bar', 'barh', 'line', 'area'])
const supportsMultiSeries = computed(() => {
  const card = selectedCard.value
  return card?.type === 'chart' && multiSeriesChartTypes.has(String(card.chartType || '').toLowerCase())
})
const hasCategoryXAxis = computed(() => {
  const card = selectedCard.value
  return card?.type === 'chart' && ['bar', 'line', 'area', 'waterfall', 'heatmap'].includes(String(card.chartType || '').toLowerCase())
})

const isLineLikeChart = computed(() => {
  const card = selectedCard.value
  return card?.type === 'chart' && ['line', 'area'].includes(String(card.chartType || '').toLowerCase())
})

function setXAxisSkip(value: unknown) {
  const card = selectedCard.value
  if (!card) return
  const number = Math.floor(Number(value))
  card.xAxisSkip = Number.isFinite(number) ? Math.max(0, Math.min(999, number)) : 0
  markDirty()
  touchCardData()
}

/// Bar / line / pie cards can plot a metric series or table columns.
const chartSource = ref<'metric' | 'table'>('metric')

function syncChartSource(card: any) {
  if (!card || card.type !== 'chart') return
  const type = String(card.chartType || '').toLowerCase()
  // A heatmap always reads from a table: it needs X / row / value columns.
  if (type === 'heatmap') {
    chartSource.value = 'table'
    return
  }
  if (type === 'scatter' || type === 'bubble') return
  const hasMetric = !!String(card.metricId || '').trim() ||
    (Array.isArray(card.metricIds) && card.metricIds.some((id: any) => !!String(id || '').trim()))
  const hasTableColumns = !!String(card.categoryColumn || '').trim() ||
    !!String(card.valueColumn || '').trim() ||
    (Array.isArray(card.valueColumns) && card.valueColumns.some((c: any) => !!String(c || '').trim()))
  chartSource.value = card.tableId && (!hasMetric || hasTableColumns) ? 'table' : 'metric'
}

watch(selectedCard, (card: any) => syncChartSource(card))

function onChartTypeChange() {
  const card = selectedCard.value
  if (!card) return
  syncChartSource(card)
  touchCardData()
}

function onChartSourceChange(value: string) {
  const card = selectedCard.value
  if (!card) return
  if (value === 'table') {
    card.metricId = null
    card.metricIds = []
  } else {
    card.tableId = null
    card.categoryColumn = null
    card.valueColumn = null
    card.valueColumns = []
    card.seriesColumn = null
  }
  touchCardData()
}

const selectedMetricIds = computed<string[]>(() => {
  const card = selectedCard.value
  if (!card) return []
  const list = (card.metricIds || []).map((id: any) => String(id ?? '').trim()).filter(Boolean)
  if (list.length) return list
  const single = String(card.metricId || '').trim()
  return single ? [single] : []
})

const selectedMetricId = computed(() => String(selectedCard.value?.metricId || selectedMetricIds.value[0] || ''))

function setMetricIds(value: unknown) {
  const card = selectedCard.value
  if (!card) return
  const ids = Array.from(new Set(
    (Array.isArray(value) ? value : [])
      .map((item: any) => String(item ?? '').trim())
      .filter(Boolean),
  )).slice(0, 12)
  card.metricIds = ids
  card.metricId = ids[0] || null
  touchCardData()
}

function setMetricId(value: unknown) {
  const card = selectedCard.value
  if (!card) return
  const id = String(value ?? '').trim()
  card.metricId = id || null
  card.metricIds = id ? [id] : []
  touchCardData()
}

/// Columns of the datasource behind the card's scalar metric — used by 响应联动字段.
const metricColumnOptions = computed(() => {
  const metricId = String(selectedCard.value?.metricId || '').trim()
  if (!metricId) return []
  const metric = (state.value?.metrics || []).find((item: any) =>
    item.id === metricId || item.name === metricId)
  if (!metric?.sourceId) return []
  const source = (state.value?.datasources || []).find((item: any) => item.id === metric.sourceId)
  return (source?.columns || []).map((column: any) => column?.name).filter(Boolean)
})

/// Columns offered for X / Y / size / label — the selected table's configured columns.
const selectedValueColumns = computed<string[]>(() => {
  const card = selectedCard.value
  if (!card) return []
  const list = (card.valueColumns || []).map((column: any) => String(column ?? '').trim()).filter(Boolean)
  if (list.length) return list
  const single = String(card.valueColumn || '').trim()
  return single ? [single] : []
})

const selectedValueColumn = computed(() => String(selectedCard.value?.valueColumn || selectedValueColumns.value[0] || ''))

function setValueColumns(value: unknown) {
  const card = selectedCard.value
  if (!card) return
  const columns = Array.from(new Set(
    (Array.isArray(value) ? value : [])
      .map((item: any) => String(item ?? '').trim())
      .filter(Boolean),
  )).slice(0, 12)
  card.valueColumns = columns
  card.valueColumn = columns[0] || null
  touchCardData()
}

function setValueColumn(value: unknown) {
  const card = selectedCard.value
  if (!card) return
  const column = String(value ?? '').trim()
  card.valueColumn = column || null
  card.valueColumns = column ? [column] : []
  touchCardData()
}

const baseSeriesPalette = [
  '#0d9488', '#3b82f6', '#f59e0b', '#ef4444', '#8b5cf6', '#10b981', '#ec4899', '#64748b',
]

const chartSeriesNames = computed<string[]>(() => {
  const card = selectedCard.value
  if (!card || card.type !== 'chart' || !supportsMultiSeries.value) return []
  const live = cardData.value[card.id]?.metric?.series
  if (Array.isArray(live) && live.length > 1) {
    return live.map((item: any, index: number) => String(item?.name || t('系列{n}', { n: index + 1 })))
  }
  if (chartSource.value === 'table') return selectedValueColumns.value.slice()
  if (chartSource.value === 'metric') {
    return selectedMetricIds.value.map((id) => {
      const metric = (state.value?.metrics || []).find((item: any) => item?.id === id || item?.name === id)
      return String(metric?.name || id)
    })
  }
  return []
})

const seriesColorRows = computed(() =>
  chartSeriesNames.value
    .map((name, index) => ({ name, index }))
    .filter((row) => row.index > 0),
)

function seriesColorValue(index: number): string {
  const card = selectedCard.value
  if (!card) return baseSeriesPalette[index % baseSeriesPalette.length]
  const custom = String(card.seriesColors?.[index] || '').trim()
  if (custom) return custom
  return index === 0
    ? (String(card.chartColor || '').trim() || ui.primary)
    : baseSeriesPalette[index % baseSeriesPalette.length]
}

function setSeriesColor(index: number, value: unknown) {
  const card = selectedCard.value
  if (!card) return
  const colors = Array.isArray(card.seriesColors) ? [...card.seriesColors] : []
  colors[index] = String(value ?? '').trim()
  card.seriesColors = colors
  markDirty()
}

const pointColumnOptions = computed(() => {
  const tableId = selectedCard.value?.tableId
  const table = (state.value?.tables || []).find((t: any) => t?.id === tableId)
  // Plain strings: a v-combobox with object items stores the whole {title,value} object,
  // which the API cannot deserialize into the string column property.
  const names = (table?.columns || [])
    .map((c: any) => (typeof c === 'string' ? c : c?.name))
    .filter((name: any) => !!name)
    .map((name: string) => name)
  // Grouped tables also output the group column, which is not part of `columns`.
  const group = String(table?.groupBy || '').trim()
  if (group) names.unshift(group.slice(group.lastIndexOf('.') + 1))
  return Array.from(new Set(names.filter(Boolean)))
})

const unitOptions = computed(() => [
  { title: 'px', value: 'px' },
  { title: 'mm', value: 'mm' },
])

const canvasUnit = computed<LengthUnit>({
  get: () => (dashboard.value?.unit === 'mm' ? 'mm' : 'px'),
  set: (unit: LengthUnit) => {
    if (!dashboard.value) return
    dashboard.value.unit = unit === 'mm' ? 'mm' : 'px'
    markDirty()
  },
})

const paperPresetOptions = computed(() => [
  { title: t('自定义'), value: CUSTOM_PAPER_KEY },
  ...PAPER_PRESETS.map((preset) => ({
    title: `${preset.name} ${t(preset.orientation === 'portrait' ? '纵向' : '横向')} · ${preset.mmWidth} × ${preset.mmHeight} mm`,
    value: preset.key,
  })),
])

function setCanvasLength(field: 'width' | 'height', value: unknown) {
  if (!dashboard.value) return
  const px = parseLength(value, canvasUnit.value)
  if (!Number.isFinite(px)) return
  dashboard.value[field] = Math.round(px * 100) / 100
  markDirty()
}

function setCardLength(card: any, field: 'x' | 'y' | 'w' | 'h', value: unknown) {
  const px = parseLength(value, canvasUnit.value)
  if (!Number.isFinite(px)) return
  card[field] = Math.round(px * 100) / 100
  markDirty()
}

const paperPreset = computed({
  get: () => (dashboard.value ? findPaperPresetKey(dashboard.value.width, dashboard.value.height) : CUSTOM_PAPER_KEY),
  set: (key: string) => {
    const preset = findPaperPreset(key)
    if (!preset || !dashboard.value) return
    dashboard.value.width = preset.width
    dashboard.value.height = preset.height
    onSizeChange()
  },
})

function buildRulerTicks(size: number, zoom: number, unit: LengthUnit) {
  const unitToPx = unit === 'mm' ? PX_PER_MM : 1
  const sizeInUnit = size / unitToPx
  const steps = unit === 'mm'
    ? [1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500]
    : [1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 4000]
  let major = steps[steps.length - 1]
  for (const step of steps) {
    if (step * unitToPx * zoom >= 48) {
      major = step
      break
    }
  }
  const minor = major / 5
  const ticks: { value: number; pos: number; major: boolean }[] = []
  for (let base = 0; base <= sizeInUnit + 0.001; base += major) {
    ticks.push({ value: base, pos: base * unitToPx * zoom, major: true })
    for (let index = 1; index < 5; index++) {
      const value = base + minor * index
      if (value > sizeInUnit) break
      ticks.push({ value, pos: value * unitToPx * zoom, major: false })
    }
  }
  return ticks
}

const horizontalTicks = computed(() =>
  dashboard.value ? buildRulerTicks(dashboard.value.width, scale.value, canvasUnit.value) : [],
)
const verticalTicks = computed(() =>
  dashboard.value ? buildRulerTicks(dashboard.value.height, scale.value, canvasUnit.value) : [],
)

function guideLimit(orientation: string) {
  if (!dashboard.value) return 0
  return orientation === 'vertical' ? Number(dashboard.value.width) || 0 : Number(dashboard.value.height) || 0
}

function ensureGuides() {
  if (!dashboard.value) return []
  if (!Array.isArray(dashboard.value.guides)) dashboard.value.guides = []
  return dashboard.value.guides
}

function guideStyle(guide: any) {
  return guide.orientation === 'vertical'
    ? { left: guide.position * scale.value + 'px' }
    : { top: guide.position * scale.value + 'px' }
}

function clampGuides() {
  if (!dashboard.value) return
  for (const guide of ensureGuides()) {
    const limit = guideLimit(guide.orientation)
    guide.position = Math.round(Math.max(0, Math.min(Number(guide.position) || 0, limit)) * 10) / 10
  }
}

function guidePositionFromClient(
  orientation: string,
  clientX: number,
  clientY: number,
  offset = 0,
) {
  const rect = canvasRef.value?.getBoundingClientRect()
  if (!rect || !dashboard.value) return 0
  const raw = orientation === 'vertical'
    ? (clientX - rect.left) / scale.value
    : (clientY - rect.top) / scale.value
  const value = (Number.isFinite(raw) ? raw : 0) - offset
  return Math.round(Math.max(0, Math.min(value, guideLimit(orientation))) * 10) / 10
}

function addGuide(orientation: 'vertical' | 'horizontal') {
  if (!dashboard.value || preview.value) return
  const guides = ensureGuides()
  if (guides.length >= 100) return
  guides.push({
    id: newId('guide'),
    orientation,
    position: Math.round(guideLimit(orientation) / 2),
  })
  markDirty()
}

function removeGuide(id: string) {
  if (!dashboard.value) return
  const guides = ensureGuides()
  const index = guides.findIndex((guide: any) => guide.id === id)
  if (index >= 0) {
    guides.splice(index, 1)
    markDirty()
  }
}

function setGuidePosition(guide: any, value: unknown) {
  const position = parseLength(value, canvasUnit.value)
  if (!Number.isFinite(position)) return
  guide.position = Math.round(Math.max(0, Math.min(position, guideLimit(guide.orientation))) * 10) / 10
  markDirty()
}

type GuideDragState = {
  orientation: 'vertical' | 'horizontal'
  guide: any | null
  startX: number
  startY: number
  offset: number
}
let guideDrag: GuideDragState | null = null

function beginRulerGuide(event: PointerEvent, orientation: 'vertical' | 'horizontal') {
  if (preview.value || event.button !== 0 || !dashboard.value) return
  guideDrag = { orientation, guide: null, startX: event.clientX, startY: event.clientY, offset: 0 }
  activeGuideId.value = ''
  window.addEventListener('pointermove', onGuidePointerMove)
  window.addEventListener('pointerup', onGuidePointerUp, { once: true })
}

function beginGuideDrag(event: PointerEvent, guide: any) {
  if (preview.value || event.button !== 0 || !dashboard.value) return
  const orientation = guide.orientation === 'horizontal' ? 'horizontal' : 'vertical'
  const pointer = guidePositionFromClient(orientation, event.clientX, event.clientY)
  guideDrag = {
    orientation,
    guide,
    startX: event.clientX,
    startY: event.clientY,
    offset: pointer - Number(guide.position || 0),
  }
  activeGuideId.value = guide.id
  window.addEventListener('pointermove', onGuidePointerMove)
  window.addEventListener('pointerup', onGuidePointerUp, { once: true })
}

function onGuidePointerMove(event: PointerEvent) {
  const state = guideDrag
  if (!state || !dashboard.value) return
  if (!state.guide) {
    if (Math.abs(event.clientX - state.startX) < 4 && Math.abs(event.clientY - state.startY) < 4) return
    const guides = ensureGuides()
    state.guide = {
      id: newId('guide'),
      orientation: state.orientation,
      position: guidePositionFromClient(state.orientation, event.clientX, event.clientY),
    }
    guides.push(state.guide)
    activeGuideId.value = state.guide.id
    markDirty()
    return
  }
  state.guide.position = guidePositionFromClient(
    state.orientation,
    event.clientX,
    event.clientY,
    state.offset,
  )
  markDirty()
}

function onGuidePointerUp(event: PointerEvent) {
  const state = guideDrag
  if (state?.guide) {
    state.guide.position = guidePositionFromClient(
      state.orientation,
      event.clientX,
      event.clientY,
      state.offset,
    )
    markDirty()
  }
  guideDrag = null
  activeGuideId.value = ''
  window.removeEventListener('pointermove', onGuidePointerMove)
}

function snapToGuide(target: number, guides: number[], threshold = 4): number | null {
  let best: number | null = null
  let distance = threshold
  for (const guide of guides) {
    const diff = Math.abs(guide - target)
    if (diff <= distance) {
      distance = diff
      best = guide
    }
  }
  return best
}

function guidePositions(orientation: 'vertical' | 'horizontal'): number[] {
  if (!showGuides.value) return []
  return (dashboard.value?.guides || [])
    .filter((guide: any) => guide.orientation === orientation)
    .map((guide: any) => Number(guide.position))
    .filter((position: number) => Number.isFinite(position))
}

const canvasStyle = computed(() => {
  const dash = dashboard.value
  if (!dash) return {}
  return {
    width: dash.width + 'px',
    height: dash.height + 'px',
    background: canvasBackgroundCss(dash),
    transform: `scale(${scale.value})`,
    transformOrigin: 'top left',
  }
})

function cardBoxStyle(card: any) {
  return {
    left: card.x + 'px',
    top: card.y + 'px',
    width: card.w + 'px',
    height: card.h + 'px',
    zIndex: card.z || 0,
  }
}

function typeLabel(type: string) {
  return cardTypes.value.find((t) => t.type === type)?.title || type
}

function imageUrl(name: string) {
  return `/api/images/${encodeURIComponent(name)}`
}

function newId(prefix: string) {
  const random = (globalThis.crypto?.randomUUID?.() || Math.random().toString(16).slice(2)).replace(/-/g, '')
  return `${prefix}_${random.slice(0, 12)}`
}

function notify(text: string) {
  snackText.value = text
  snack.value = true
}

function markDirty() {
  dirty.value = true
}

function touchCard() {
  markDirty()
}

/// Current value of a parameter card, falling back to the card's default.
function paramValue(card: any) {
  const key = String(card?.paramName || '').trim()
  if (!key) return String(card?.paramDefault || '')
  const params = dashboard.value?.params || {}
  if (Object.prototype.hasOwnProperty.call(params, key)) return String(params[key] ?? '')
  const cardDefault = String(card?.paramDefault || '')
  const project = dashboard.value?.project || '默认项目'
  const definition = (state.value?.parameters || []).find(
    (parameter: any) =>
      String(parameter?.name || '').trim().toLowerCase() === key.toLowerCase() &&
      (parameter?.project || '默认项目') === project,
  )
  if (definition?.type === 'date' && (!cardDefault || cardDefault === String(definition.defaultValue || ''))) {
    const resolved = state.value?.parameterDefaults?.[String(definition.id || '')]
    return String(resolved ?? cardDefault)
  }
  return cardDefault
}

/// Writes a parameter input back into dashboard.Params and refreshes every card's data.
function setParam(card: any, value: string) {
  const key = String(card?.paramName || '').trim()
  if (!key || !dashboard.value) return
  if (!dashboard.value.params) dashboard.value.params = {}
  if (String(dashboard.value.params[key] ?? '') === value) return
  dashboard.value.params[key] = value
  if (!preview.value) markDirty()

  const changedKeys = new Set<string>([key.toLowerCase()])
  const definitions = state.value?.parameters || []
  const project = dashboard.value?.project || '默认项目'
  const cards = currentCanvas.value?.cards || []
  // Parent selection changes: reset dependent enum parameters to 全部 so the narrowed child
  // options start from a valid selection; refresh their cards too.
  for (const dependent of dependentParameterNames(definitions, key)) {
    const paramCard = cards.find((item: any) =>
      item?.type === 'param' && String(item?.paramName || '').trim().toLowerCase() === dependent)
    if (!paramCard && !(dependent in (dashboard.value.params || {}))) continue
    const definition = definitions.find((item: any) =>
      String(item?.name || '').trim().toLowerCase() === dependent &&
      (item?.project || '默认项目') === project)
    const selectLike = definition?.type === 'enum' || paramCard?.paramInput === 'select'
    const next = selectLike
      ? ALL_VALUE
      : String(paramCard?.paramDefault ?? definition?.defaultValue ?? '').trim()
    if (String(dashboard.value.params[dependent] ?? '') !== next) {
      dashboard.value.params[dependent] = next
      changedKeys.add(dependent)
    }
  }

  // Only refresh cards that actually read this parameter (or one of the reset child parameters);
  // fall back to the whole canvas when the dependency map is missing or the change is large.
  const affected = Object.entries(cardDependencies.value)
    .filter(([, parameters]) => (parameters || []).some((name) => changedKeys.has(String(name).toLowerCase())))
    .map(([id]) => id)

  if (Object.keys(cardDependencies.value).length === 0) {
    scheduleData()
    return
  }
  if (affected.length === 0) return
  scheduleData(affected.length <= 8 ? affected : undefined)
}

function touchCardData() {
  markDirty()
  const card = selectedCard.value
  scheduleData(card?.id ? [card.id] : undefined)
}

function addPlaceholder() {
  const card = selectedCard.value
  if (!card) return
  if (!Array.isArray(card.placeholders)) card.placeholders = []

  const used = new Set(card.placeholders.map((p: any) => String(p?.key || '')))
  let index = card.placeholders.length + 1
  let key = `k${index}`
  while (used.has(key)) {
    index += 1
    key = `k${index}`
  }

  card.placeholders.push({
    key,
    metricId: scalarMetricOptions.value[0]?.value || null,
    format: null,
    prefix: null,
    suffix: null,
  })
  touchCardData()
}

function removePlaceholder(index: number) {
  const card = selectedCard.value
  if (!card || !Array.isArray(card.placeholders)) return
  card.placeholders.splice(index, 1)
  touchCardData()
}

function insertPlaceholderTokens() {
  const card = selectedCard.value
  if (!card) return
  const tokens = (card.placeholders || [])
    .map((p: any) => String(p?.key || '').trim())
    .filter((key: string) => key.length > 0)
    .map((key: string) => `{{${key}}}`)
  if (!tokens.length) return

  card.text = `${card.text || ''}${card.text ? ' ' : ''}${tokens.join(' ')}`
  markDirty()
}

function setStartCanvas(canvas: any) {
  if (!canvas.isStart) {
    canvas.isStart = true
    return
  }
  for (const item of dashboard.value.canvases) item.isStart = item.id === canvas.id
  markDirty()
}

function onSizeChange() {
  dashboard.value.width = Math.max(320, Math.min(4000, Number(dashboard.value.width) || 1280))
  dashboard.value.height = Math.max(240, Math.min(4000, Number(dashboard.value.height) || 800))
  clampGuides()
  markDirty()
  nextTick(fitCanvas)
}

function clampCard(card: any) {
  const dash = dashboard.value
  card.w = Math.max(60, Math.min(Number(card.w) || 300, dash.width))
  card.h = Math.max(40, Math.min(Number(card.h) || 180, dash.height))
  card.x = Math.max(0, Math.min(Number(card.x) || 0, dash.width - card.w))
  card.y = Math.max(0, Math.min(Number(card.y) || 0, dash.height - card.h))
  markDirty()
}

// ---------------------------------------------------------------- undo / redo

const HISTORY_LIMIT = 50
const undoStack = ref<string[]>([])
const redoStack = ref<string[]>([])
const canUndo = computed(() => undoStack.value.length > 0)
const canRedo = computed(() => redoStack.value.length > 0)
/// Snapshot of the last committed state; a debounced deep watch pushes it when the dashboard changes.
let historyBaseline = ''
let historyReady = false
let historyTimer: ReturnType<typeof setTimeout> | null = null

function historySnapshot() {
  return dashboard.value ? JSON.stringify(dashboard.value) : ''
}

function cancelHistoryTimer() {
  if (historyTimer) {
    clearTimeout(historyTimer)
    historyTimer = null
  }
}

/// Commits the current state as the new baseline, pushing the previous baseline onto the undo stack.
function flushHistory() {
  cancelHistoryTimer()
  if (!historyReady || !dashboard.value) return
  const current = historySnapshot()
  if (current === historyBaseline) return
  if (historyBaseline) {
    undoStack.value.push(historyBaseline)
    if (undoStack.value.length > HISTORY_LIMIT) undoStack.value.shift()
  }
  redoStack.value = []
  historyBaseline = current
}

/// Debounced so a drag / slider / color picker burst becomes a single undo step.
function scheduleHistory() {
  if (!historyReady) return
  cancelHistoryTimer()
  historyTimer = setTimeout(() => {
    historyTimer = null
    flushHistory()
  }, 400)
}

/// Baseline reset after loading or saving: past states belong to a different saved version.
function resetHistory() {
  cancelHistoryTimer()
  undoStack.value = []
  redoStack.value = []
  historyBaseline = historySnapshot()
  historyReady = !!dashboard.value
}

function restoreHistory(snapshot: string) {
  historyReady = false
  const restored = JSON.parse(snapshot)
  if (!Array.isArray(restored.guides)) restored.guides = []
  dashboard.value = restored
  if (!restored.canvases?.some((c: any) => c.id === selectedCanvasId.value)) {
    selectedCanvasId.value = restored.canvases?.find((c: any) => c.isStart)?.id || restored.canvases?.[0]?.id || ''
  }
  extraSelectedIds.value = []
  if (selectedCardId.value && !restored.canvases?.some((c: any) =>
    (c.cards || []).some((card: any) => card.id === selectedCardId.value))) {
    selectedCardId.value = ''
  }
  historyBaseline = snapshot
  nextTick(() => {
    historyReady = true
    markDirty()
    if (!preview.value) void loadData(undefined, true)
  })
}

function undo() {
  if (preview.value) return
  flushHistory()
  if (!undoStack.value.length) return
  const previous = undoStack.value.pop()!
  redoStack.value.push(historySnapshot())
  restoreHistory(previous)
}

function redo() {
  if (preview.value) return
  flushHistory()
  if (!redoStack.value.length) return
  const next = redoStack.value.pop()!
  undoStack.value.push(historySnapshot())
  restoreHistory(next)
}

watch(dashboard, () => {
  if (!historyReady) return
  scheduleHistory()
}, { deep: true })

// ---------------------------------------------------------------- loading

async function load() {
  loading.value = true
  try {
    const [def, appState] = await Promise.all([
      apiFetch<any>(`/api/dashboards/${encodeURIComponent(route.params.id as string)}`),
      apiFetch<any>('/api/state'),
    ])
    if (!Array.isArray(def.guides)) def.guides = []
    dashboard.value = def
    state.value = appState
    selectedCanvasId.value = def.canvases?.find((c: any) => c.isStart)?.id || def.canvases?.[0]?.id || ''
    resetHistory()
    await nextTick()
    fitCanvas()
    await loadData(undefined, true)
  } catch (e: any) {
    notify(e?.message || t('加载报告失败'))
  } finally {
    loading.value = false
    await nextTick()
    fitCanvas()
  }
}

/// True when the card that produced the pick lives on the canvas being viewed.
const crossSourceOnThisCanvas = computed(() =>
  !!crossFilter.value && (currentCanvas.value?.cards || []).some((card: any) => card.id === crossFilter.value!.cardId),
)

/// Cross filter picked on a chart: { source card, column, values }. It survives canvas switches
/// so a pick made on one canvas keeps narrowing the others.
const crossFilter = ref<{ cardId: string; field: string; values: string[] } | null>(null)

/// Clicking a bar / slice / funnel step narrows the other cards; Ctrl/Cmd+click adds to the set.
function onCrossSelect(card: any, payload: { index: number; label: string; additive?: boolean }) {
  const field = cardData.value[card.id]?.metric?.categoryField || card.categoryColumn
  const value = String(payload?.label || '').trim()
  if (!field || !value) return

  const current = crossFilter.value
  const sameSource = !!current && current.cardId === card.id && current.field === field

  if (payload.additive && sameSource) {
    const values = current!.values.includes(value)
      ? current!.values.filter((item) => item !== value)
      : [...current!.values, value]
    crossFilter.value = values.length ? { ...current!, values } : null
  } else if (sameSource && current!.values.length === 1 && current!.values[0] === value) {
    crossFilter.value = null   // plain click on the only pick clears it
  } else {
    crossFilter.value = { cardId: card.id, field, values: [value] }
  }
  void loadData(undefined, true)
}

function clearCrossFilter() {
  if (!crossFilter.value) return
  crossFilter.value = null
  void loadData(undefined, true)
}

/// Evaluates the whole canvas, or only the given cards when ids are passed.
async function loadData(cardIds?: string[], refresh = false) {
  if (!dashboard.value || !currentCanvas.value) return
  dataLoading.value = true
  const touched = cardIds?.length
    ? cardIds
    : (currentCanvas.value.cards || []).map((card: any) => card.id)
  for (const id of touched) cardLoading.value[id] = true
  try {
    const body: any = { dashboard: dashboard.value, canvasId: currentCanvas.value.id }
    if (cardIds?.length) body.cardIds = cardIds
    if (refresh) body.refresh = true
    if (crossFilter.value) {
      body.crossCardId = crossFilter.value.cardId
      body.crossField = crossFilter.value.field
      body.crossValue = crossFilter.value.values[0]
      body.crossValues = [...crossFilter.value.values]
    }
    const res = await apiFetch<any>('/api/dashboards/data', {
      method: 'POST',
      body: JSON.stringify(body),
    })
    const cards = res.cards || {}
    if (res.dependencies && typeof res.dependencies === 'object') cardDependencies.value = res.dependencies
    cardData.value = cardIds?.length ? { ...cardData.value, ...cards } : cards
  } catch (e: any) {
    if (!cardIds?.length) cardData.value = {}
    notify(e?.message || t('数据加载失败'))
  } finally {
    dataLoading.value = false
    for (const id of touched) delete cardLoading.value[id]
  }
}

let dataTimer: ReturnType<typeof setTimeout> | null = null
let pendingCardIds: string[] | undefined

/// card id → parameter names its data depends on (from the server), so a parameter change only
/// refreshes the affected cards instead of the whole canvas.
const cardDependencies = ref<Record<string, string[]>>({})
/// Cards currently being (re)loaded — a local refresh only spins the affected cards.
const cardLoading = ref<Record<string, boolean>>({})

function scheduleData(cardIds?: string[]) {
  if (cardIds?.length) {
    const merged = new Set([...(pendingCardIds || []), ...cardIds])
    // Too many cards in one batch is no cheaper than the whole canvas.
    pendingCardIds = merged.size > 8 ? undefined : Array.from(merged)
  } else {
    pendingCardIds = undefined
  }

  if (dataTimer) clearTimeout(dataTimer)
  dataTimer = setTimeout(() => {
    const ids = pendingCardIds
    pendingCardIds = undefined
    loadData(ids)
  }, 350)
}

/// Scatter / bubble column bindings must be strings (or empty). Older drafts or a widget
/// returning an object would otherwise fail JSON deserialization on the server.
function normalizeCardColumns() {
  const canvases = dashboard.value?.canvases || []
  for (const canvas of canvases) {
    for (const card of canvas?.cards || []) {
      for (const field of ['xColumn', 'yColumn', 'sizeColumn', 'labelColumn']) {
        const value = card?.[field]
        if (typeof value === 'string') {
          const trimmed = value.trim()
          card[field] = trimmed.length > 0 ? trimmed : null
        } else if (value && typeof value === 'object') {
          const fallback = (value as any).value ?? (value as any).title ?? null
          card[field] = typeof fallback === 'string' && fallback.trim().length > 0 ? fallback.trim() : null
        } else if (value !== null && value !== undefined) {
          card[field] = null
        }
      }
    }
  }
}

watch(selectedCanvasId, async () => {
  selectedCardId.value = ''
  extraSelectedIds.value = []
  await nextTick()
  fitCanvas()
  await loadData(undefined, true)
})

// ---------------------------------------------------------------- save / export

async function save(silent = false) {
  if (!dashboard.value) return false
  normalizeCardColumns()
  saving.value = true
  try {
    const saved = await apiFetch<any>('/api/dashboards', {
      method: 'POST',
      body: JSON.stringify(dashboard.value),
    })
    if (!Array.isArray(saved.guides)) saved.guides = []
    dashboard.value = saved
    if (!saved.canvases.some((c: any) => c.id === selectedCanvasId.value)) {
      selectedCanvasId.value = saved.canvases[0]?.id || ''
    }
    extraSelectedIds.value = []
    resetHistory()
    dirty.value = false
    if (!silent) notify(t('已保存'))
    await loadData(undefined, true)
    return true
  } catch (e: any) {
    notify(e?.message || t('保存失败'))
    return false
  } finally {
    saving.value = false
  }
}

async function exportFile(format: 'html' | 'pdf' | 'png', all: boolean) {
  if (dirty.value && !(await save(true))) return
  exporting.value = true
  try {
    const id = encodeURIComponent(dashboard.value.id)
    const canvas = encodeURIComponent(currentCanvas.value?.id || '')
    const url = `/api/dashboards/${id}/export?format=${format}&canvasId=${canvas}${all ? '&all=1' : ''}`
    const res = await fetch(url, { credentials: 'include', headers: { 'Accept-Language': locale.value } })
    if (!res.ok) {
      const data = await res.json().catch(() => null)
      throw new Error(data?.error || t('导出失败：{status}', { status: res.status }))
    }
    const blob = await res.blob()
    const link = document.createElement('a')
    link.href = URL.createObjectURL(blob)
    link.download = `${dashboard.value.name}.${format}`
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(link.href), 4000)
    notify(t('文件已生成'))
  } catch (e: any) {
    notify(e?.message || t('导出失败'))
  } finally {
    exporting.value = false
  }
}

// ---------------------------------------------------------------- canvas / cards

function selectCanvas(id: string) {
  if (id) selectedCanvasId.value = id
}

function addCanvas() {
  const index = dashboard.value.canvases.length + 1
  const canvas = { id: newId('canvas'), name: t('画布 {index}', { index }), isStart: false, cards: [] }
  dashboard.value.canvases.push(canvas)
  selectedCanvasId.value = canvas.id
  selectedCardId.value = ''
  markDirty()
}

function deleteCanvas() {
  if (dashboard.value.canvases.length <= 1) return
  if (!confirm(t('删除画布「{name}」？画布上的卡片会一起删除。', { name: currentCanvas.value.name }))) return
  const index = dashboard.value.canvases.findIndex((c: any) => c.id === currentCanvas.value.id)
  dashboard.value.canvases.splice(index, 1)
  if (!dashboard.value.canvases.some((c: any) => c.isStart)) dashboard.value.canvases[0].isStart = true
  selectedCanvasId.value = dashboard.value.canvases[0].id
  markDirty()
}

function findSpot(width: number, height: number) {
  const dash = dashboard.value
  const cards = currentCanvas.value.cards
  const maxX = Math.max(0, dash.width - width)
  const maxY = Math.max(0, dash.height - height)
  let x = 40
  let y = 40
  let guard = 0
  const hits = (cx: number, cy: number) =>
    cards.some((c: any) => cx < c.x + c.w && cx + width > c.x && cy < c.y + c.h && cy + height > c.y)
  while (hits(x, y) && guard++ < 400) {
    x += 24
    y += 24
    if (x > maxX) {
      x = 40
      y += 24
    }
    if (y > maxY) {
      y = 40
      x += 24
    }
  }
  return { x: Math.min(x, maxX), y: Math.min(y, maxY) }
}

/// Appearance modes for the selected card. "custom" starts from the currently rendered colour.
const selectedBackgroundMode = computed<ColorMode>({
  get: () => (selectedCard.value ? cardBackgroundMode(selectedCard.value) : 'theme'),
  set: (mode) => {
    const card = selectedCard.value
    if (!card) return
    card.backgroundMode = mode
    if (mode === 'custom' && isLegacyCardBackground(card.background)) {
      card.background = ui.isDark ? DARK_CARD_BACKGROUND : DEFAULT_CARD_BACKGROUND
    }
    markDirty()
  },
})

const selectedBorderMode = computed<ColorMode>({
  get: () => (selectedCard.value ? cardBorderMode(selectedCard.value) : 'theme'),
  set: (mode) => {
    const card = selectedCard.value
    if (!card) return
    card.borderMode = mode
    if (mode === 'custom' && isLegacyBorder(card.borderColor)) {
      card.borderColor = ui.isDark ? DARK_CARD_BORDER : DEFAULT_CARD_BORDER
    }
    markDirty()
  },
})

const selectedTextColorMode = computed<ColorMode>({
  get: () => (selectedCard.value ? cardTextColorMode(selectedCard.value) : 'theme'),
  set: (mode) => {
    const card = selectedCard.value
    if (!card) return
    card.textColorMode = mode
    if (mode === 'custom' && isLegacyTextColor(card.color)) {
      card.color = ui.isDark ? DARK_TEXT_COLOR : DEFAULT_TEXT_COLOR
    }
    markDirty()
  },
})

const chartFollowsTheme = computed<boolean>({
  get: () => !String(selectedCard.value?.chartColor || '').trim(),
  set: (follow) => {
    const card = selectedCard.value
    if (!card) return
    card.chartColor = follow ? '' : ui.primary
    markDirty()
  },
})

const canvasBackgroundMode = computed<ColorMode>({
  get: () => (dashboard.value ? dashboardBackgroundMode(dashboard.value) : 'theme'),
  set: (mode) => {
    const dash = dashboard.value
    if (!dash) return
    dash.backgroundMode = mode
    if (mode === 'custom' && isLegacyCanvasBackground(dash.background)) {
      dash.background = ui.isDark ? DARK_CANVAS_BACKGROUND : DEFAULT_CANVAS_BACKGROUND
    }
    markDirty()
  },
})

function normalizeStartRow() {
  const card = selectedCard.value
  if (!card) return
  const number = Math.floor(Number(card.startRow))
  card.startRow = Number.isFinite(number) ? Math.max(1, number) : 1
  markDirty()
}

function addCard(type: string) {
  const defaults: Record<string, any> = {
    metric: { w: 300, h: 170, title: t('指标'), valueSize: 44 },
    chart: { w: 560, h: 340, title: t('图表'), chartType: 'bar' },
    table: { w: 600, h: 380, title: t('表格'), startRow: 1, maxRows: 12, fontSize: 12 },
    text: { w: 360, h: 150, title: '', text: t('在右侧属性面板编辑文本'), fontSize: 16 },
    image: { w: 340, h: 220, title: t('图片') },
    param: { w: 240, h: 110, title: '', paramLabel: t('参数'), paramName: '', paramInput: 'text', paramDefault: '' },
  }
  const config = defaults[type] || defaults.text
  const spot = findSpot(config.w, config.h)
  const card = {
    id: newId('card'),
    type,
    x: spot.x,
    y: spot.y,
    z: Math.max(0, ...currentCanvas.value.cards.map((c: any) => c.z || 0)) + 1,
    titleAlign: 'left',
    cellAlign: 'left',
    hiddenColumns: [],
    legendPosition: 'auto',
    legendOffset: 6,
    legendOffsetSpec: '',
    background: '#ffffff',
    backgroundMode: 'theme',
    borderColor: '#e5e7eb',
    borderMode: 'theme',
    cornerRadius: 10,
    shadow: true,
    color: '#111827',
    textColorMode: 'theme',
    fontFamily: '',
    chartColor: '',
    seriesColors: [],
    smoothLine: false,
    align: 'left',
    fontSize: 15,
    fit: 'cover',
    showLegend: true,
    tableLayoutId: '',
    ...config,
  }
  currentCanvas.value.cards.push(card)
  selectedCardId.value = card.id
  markDirty()
  scheduleData()
}

function selectCard(id: string) {
  selectedCardId.value = id
  extraSelectedIds.value = []
}

/// All selected card ids: the primary card (properties panel) plus Ctrl+click extras.
const selectedIds = computed<string[]>(() =>
  selectedCardId.value ? [selectedCardId.value, ...extraSelectedIds.value] : [...extraSelectedIds.value],
)

function isCardSelected(card: any) {
  return card.id === selectedCardId.value || extraSelectedIds.value.includes(card.id)
}

/// Ctrl/Cmd+click toggles a card in the multi-selection used by align / distribute.
function toggleMultiSelect(id: string) {
  if (id === selectedCardId.value) {
    // Demote the primary card: the most recent extra takes its place so the panel stays valid.
    const extras = extraSelectedIds.value
    if (!extras.length) return
    extraSelectedIds.value = extras.slice(0, -1)
    selectedCardId.value = extras[extras.length - 1]
    return
  }
  const index = extraSelectedIds.value.indexOf(id)
  if (index >= 0) extraSelectedIds.value.splice(index, 1)
  else extraSelectedIds.value.push(id)
}

function onCardClick(card: any, event?: MouseEvent) {
  if (preview.value) {
    if (card.linkCanvasId) selectCanvas(card.linkCanvasId)
    return
  }
  if (suppressNextClick) {
    // A drag ends with a click on the same card; keep the multi-selection instead of collapsing it.
    suppressNextClick = false
    return
  }
  if (event && (event.ctrlKey || event.metaKey)) {
    toggleMultiSelect(card.id)
    return
  }
  selectCard(card.id)
}

// ---------------------------------------------------------------- align / distribute / auto layout

const alignButtons = computed<Array<{ mode: AlignMode; icon: string; title: string }>>(() => [
  { mode: 'left', icon: 'mdi-align-horizontal-left', title: t('左对齐') },
  { mode: 'hcenter', icon: 'mdi-align-horizontal-center', title: t('水平居中') },
  { mode: 'right', icon: 'mdi-align-horizontal-right', title: t('右对齐') },
  { mode: 'top', icon: 'mdi-align-vertical-top', title: t('顶部对齐') },
  { mode: 'vcenter', icon: 'mdi-align-vertical-center', title: t('垂直居中') },
  { mode: 'bottom', icon: 'mdi-align-vertical-bottom', title: t('底部对齐') },
])

const distributeButtons = computed<Array<{ axis: DistributeAxis; icon: string; title: string }>>(() => [
  { axis: 'horizontal', icon: 'mdi-align-horizontal-distribute', title: t('水平等距分布') },
  { axis: 'vertical', icon: 'mdi-align-vertical-distribute', title: t('垂直等距分布') },
])

function selectedCanvasCards(): any[] {
  const ids = new Set(selectedIds.value)
  return (currentCanvas.value?.cards || []).filter((card: any) => ids.has(card.id))
}

function applyAlign(mode: AlignMode) {
  const cards = selectedCanvasCards()
  if (cards.length < 2 || !dashboard.value) return
  alignCards(cards, mode, dashboard.value.width, dashboard.value.height)
  markDirty()
}

function applyDistribute(axis: DistributeAxis) {
  const cards = selectedCanvasCards()
  if (cards.length < 3 || !dashboard.value) return
  distributeCards(cards, axis, dashboard.value.width, dashboard.value.height)
  markDirty()
}

const arranging = ref(false)

/// Deterministic 12-column grid arrangement of the current canvas (server engine, undoable).
async function autoArrange() {
  if (!dashboard.value || !currentCanvas.value || arranging.value) return
  arranging.value = true
  try {
    const res = await apiFetch<any>('/api/dashboards/auto-layout', {
      method: 'POST',
      body: JSON.stringify({ dashboard: dashboard.value, canvasId: currentCanvas.value.id }),
    })
    const byId = new Map<string, any>((res.placements || []).map((item: any) => [item.cardId, item]))
    let moved = 0
    for (const card of currentCanvas.value.cards || []) {
      const box = byId.get(card.id)
      if (!box) continue
      card.x = box.x
      card.y = box.y
      card.w = box.w
      card.h = box.h
      moved += 1
    }
    if (moved) {
      markDirty()
      notify(t('已按网格重新排版 {count} 张卡片', { count: moved }))
    }
  } catch (e: any) {
    notify(e?.message || t('自动排版失败'))
  } finally {
    arranging.value = false
  }
}

// ---------------------------------------------------------------- report theme tokens

const themePresets = THEME_PRESETS
const themeColorTokens = computed(() => THEME_COLOR_TOKENS.map((token) => ({ ...token, label: t(token.label) })))

const activeThemePreset = computed(() => {
  const theme = dashboard.value?.theme
  if (!theme || !theme.primary) return ''
  const preset = THEME_PRESETS.find((item) => item.tokens.primary === theme.primary && item.tokens.surface === theme.surface)
  return preset?.key || ''
})

/// Lazily creates the token object on the dashboard (the server drops it again when all empty).
function ensureTheme(): any {
  const dash = dashboard.value
  if (!dash.theme || typeof dash.theme !== 'object') dash.theme = emptyThemeTokens()
  if (!Array.isArray(dash.theme.chartColors)) dash.theme.chartColors = []
  if (typeof dash.theme.fontFamily !== 'string') dash.theme.fontFamily = ''
  return dash.theme
}

function loadThemePreset(key: string) {
  const preset = THEME_PRESETS.find((item) => item.key === key)
  if (!preset) return
  dashboard.value.theme = JSON.parse(JSON.stringify({ ...emptyThemeTokens(), ...preset.tokens }))
  markDirty()
}

function setThemeColor(key: string, event: Event) {
  const value = (event.target as HTMLInputElement).value
  ensureTheme()[key] = value
  markDirty()
}

function clearThemeColor(key: string) {
  ensureTheme()[key] = ''
  markDirty()
}

const themeRadiusValue = computed(() => dashboard.value?.theme?.radius ?? '')
function setThemeRadius(value: unknown) {
  const raw = String(value ?? '').trim()
  const number = Number(raw)
  ensureTheme().radius = raw !== '' && Number.isFinite(number) ? Math.max(0, Math.min(48, Math.round(number))) : null
  markDirty()
}

const themePaddingValue = computed(() => dashboard.value?.theme?.padding ?? '')
function setThemePadding(value: unknown) {
  const raw = String(value ?? '').trim()
  const number = Number(raw)
  ensureTheme().padding = raw !== '' && Number.isFinite(number) ? Math.max(0, Math.min(64, Math.round(number))) : null
  markDirty()
}

const themeShadowOptions = computed(() => [
  { title: t('不统一（保留卡片设置）'), value: '' },
  { title: t('启用阴影'), value: 'on' },
  { title: t('关闭阴影'), value: 'off' },
])
const themeShadowValue = computed(() => {
  const shadow = dashboard.value?.theme?.shadow
  return shadow === true ? 'on' : shadow === false ? 'off' : ''
})
function setThemeShadow(value: unknown) {
  ensureTheme().shadow = value === 'on' ? true : value === 'off' ? false : null
  markDirty()
}

function setThemeFont(value: unknown) {
  ensureTheme().fontFamily = String(value || '')
  markDirty()
}

const applyingTheme = ref<'' | 'canvas' | 'all'>('')

/// Applies the tokens server-side (deterministic applier): whole report or current canvas only.
async function applyTheme(scope: 'canvas' | 'all') {
  if (!dashboard.value || applyingTheme.value) return
  applyingTheme.value = scope
  try {
    const body: any = { dashboard: dashboard.value }
    if (scope === 'canvas') body.canvasId = currentCanvas.value?.id
    const res = await apiFetch<any>('/api/dashboards/apply-theme', {
      method: 'POST',
      body: JSON.stringify(body),
    })
    const next = res?.dashboard
    if (!next) return
    if (!Array.isArray(next.guides)) next.guides = []
    // Keep the (normalised) tokens editable even if the response omitted an empty theme.
    if (!next.theme && dashboard.value.theme) next.theme = dashboard.value.theme
    dashboard.value = next
    extraSelectedIds.value = []
    markDirty()
    notify(t('已应用主题到 {count} 张卡片', { count: Number(res?.applied ?? 0) }))
  } catch (e: any) {
    notify(e?.message || t('应用主题失败'))
  } finally {
    applyingTheme.value = ''
  }
}

function removeSelected() {
  if (!selectedCard.value) return
  const cards = currentCanvas.value.cards
  const index = cards.findIndex((c: any) => c.id === selectedCard.value.id)
  if (index >= 0) cards.splice(index, 1)
  selectedCardId.value = ''
  extraSelectedIds.value = []
  markDirty()
}

function duplicateSelected() {
  if (!selectedCard.value) return
  const copy = JSON.parse(JSON.stringify(selectedCard.value))
  copy.id = newId('card')
  copy.x = Math.min(copy.x + 20, dashboard.value.width - copy.w)
  copy.y = Math.min(copy.y + 20, dashboard.value.height - copy.h)
  copy.z = Math.max(0, ...currentCanvas.value.cards.map((c: any) => c.z || 0)) + 1
  currentCanvas.value.cards.push(copy)
  selectedCardId.value = copy.id
  markDirty()
  scheduleData()
}

function moveLayer(direction: number) {
  if (!selectedCard.value) return
  const cards = currentCanvas.value.cards
  const zs = cards.map((c: any) => c.z || 0)
  selectedCard.value.z = direction > 0 ? Math.max(...zs) + 1 : Math.min(...zs) - 1
  markDirty()
}

// ---------------------------------------------------------------- drag / resize

type DragState = {
  card: any
  dir: string
  sx: number
  sy: number
  ox: number
  oy: number
  ow: number
  oh: number
}
const drag = ref<DragState | null>(null)
/// True after a drag that actually moved the card, so the trailing click does not collapse a multi-selection.
let suppressNextClick = false

function beginDrag(event: PointerEvent, card: any, dir = '') {
  if (preview.value || event.button !== 0) return
  // Ctrl/Cmd+click only toggles the multi-selection (handled by click); it never starts a drag.
  if (event.ctrlKey || event.metaKey) return
  if (!isCardSelected(card)) {
    selectedCardId.value = card.id
    extraSelectedIds.value = []
  }
  suppressNextClick = false
  drag.value = {
    card,
    dir,
    sx: event.clientX,
    sy: event.clientY,
    ox: card.x,
    oy: card.y,
    ow: card.w,
    oh: card.h,
  }
  document.body.style.userSelect = 'none'
  window.addEventListener('pointermove', onDragMove)
  window.addEventListener('pointerup', endDrag, { once: true })
  event.preventDefault()
}

function onDragMove(event: PointerEvent) {
  const state = drag.value
  if (!state) return
  const dx = (event.clientX - state.sx) / scale.value
  const dy = (event.clientY - state.sy) / scale.value
  if (Math.abs(dx) > 2 || Math.abs(dy) > 2) suppressNextClick = true
  const dash = dashboard.value
  const snap = (value: number) => Math.round(value / 4) * 4
  const card = state.card
  const vGuides = guidePositions('vertical')
  const hGuides = guidePositions('horizontal')

  if (!state.dir) {
    let nx = snap(state.ox + dx)
    let ny = snap(state.oy + dy)
    let deltaX: number | null = null
    let deltaY: number | null = null
    for (const offset of [0, card.w]) {
      const guide = snapToGuide(nx + offset, vGuides)
      if (guide !== null) {
        const delta = guide - (nx + offset)
        if (deltaX === null || Math.abs(delta) < Math.abs(deltaX)) deltaX = delta
      }
    }
    for (const offset of [0, card.h]) {
      const guide = snapToGuide(ny + offset, hGuides)
      if (guide !== null) {
        const delta = guide - (ny + offset)
        if (deltaY === null || Math.abs(delta) < Math.abs(deltaY)) deltaY = delta
      }
    }
    if (deltaX !== null) nx += deltaX
    if (deltaY !== null) ny += deltaY
    card.x = Math.max(0, Math.min(nx, dash.width - card.w))
    card.y = Math.max(0, Math.min(ny, dash.height - card.h))
  } else {
    if (state.dir.includes('e')) {
      card.w = Math.max(80, Math.min(snap(state.ow + dx), dash.width - card.x))
      const guide = snapToGuide(card.x + card.w, vGuides)
      if (guide !== null && guide >= card.x + 80) card.w = Math.min(guide - card.x, dash.width - card.x)
    }
    if (state.dir.includes('s')) {
      card.h = Math.max(60, Math.min(snap(state.oh + dy), dash.height - card.y))
      const guide = snapToGuide(card.y + card.h, hGuides)
      if (guide !== null && guide >= card.y + 60) card.h = Math.min(guide - card.y, dash.height - card.y)
    }
    if (state.dir.includes('w')) {
      const nextX = Math.max(0, Math.min(snap(state.ox + dx), state.ox + state.ow - 80))
      card.x = nextX
      card.w = state.ow + (state.ox - nextX)
      const guide = snapToGuide(card.x, vGuides)
      if (guide !== null && guide <= card.x + card.w - 80) {
        const newX = Math.max(0, guide)
        card.w = card.x + card.w - newX
        card.x = newX
      }
    }
    if (state.dir.includes('n')) {
      const nextY = Math.max(0, Math.min(snap(state.oy + dy), state.oy + state.oh - 60))
      card.y = nextY
      card.h = state.oh + (state.oy - nextY)
      const guide = snapToGuide(card.y, hGuides)
      if (guide !== null && guide <= card.y + card.h - 60) {
        const newY = Math.max(0, guide)
        card.h = card.y + card.h - newY
        card.y = newY
      }
    }
  }
  dirty.value = true
}

function endDrag() {
  drag.value = null
  document.body.style.userSelect = ''
  window.removeEventListener('pointermove', onDragMove)
}

// ---------------------------------------------------------------- preview / zoom

function togglePreview() {
  preview.value = !preview.value
  toolbarHidden.value = false
  clearToolbarTimer()
  selectedCardId.value = ''
  nextTick(() => {
    fitCanvas()
    if (preview.value) loadData(undefined, true)
  })
}

function fitCanvas() {
  const el = workspaceRef.value
  const dash = dashboard.value
  if (!el || !dash) return
  const chrome = rulerOffset.value + 72
  const availableW = Math.max(200, el.clientWidth - chrome)
  const availableH = Math.max(160, el.clientHeight - chrome)
  const next = Math.min(availableW / dash.width, availableH / dash.height, 1)
  scale.value = Math.max(0.2, Math.floor(next * 100) / 100)
}

function onResize() {
  fitCanvas()
}

// ---------------------------------------------------------------- image

function pickImage() {
  imageInput.value?.click()
}

async function onImageSelected(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || !selectedCard.value) return
  uploading.value = true
  try {
    const body = new FormData()
    body.append('file', file)
    const res = await fetch('/api/dashboard-images', { method: 'POST', body, credentials: 'include', headers: { 'Accept-Language': locale.value } })
    const data = await res.json().catch(() => null)
    if (!res.ok) throw new Error(data?.error || t('上传失败'))
    selectedCard.value.imageName = data.name
    markDirty()
  } catch (e: any) {
    notify(e?.message || t('图片上传失败'))
  } finally {
    uploading.value = false
  }
}

// ---------------------------------------------------------------- keyboard / lifecycle

function isTyping(target: EventTarget | null) {
  const el = target as HTMLElement | null
  if (!el) return false
  const tag = el.tagName
  return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || el.isContentEditable
}

function onKeydown(event: KeyboardEvent) {
  // In preview, Esc brings the hidden toolbar back (the mouse may be far from the top edge).
  if (preview.value) {
    if (event.key === 'Escape' && toolbarHidden.value) {
      event.preventDefault()
      showToolbar()
    }
    return
  }
  if (isTyping(event.target)) return
  const mod = event.ctrlKey || event.metaKey
  const key = event.key.toLowerCase()
  if (mod && key === 'z') {
    event.preventDefault()
    if (event.shiftKey) redo()
    else undo()
    return
  }
  if (mod && key === 'y') {
    event.preventDefault()
    redo()
    return
  }
  if (!selectedCard.value) return
  if (event.key === 'Delete' || event.key === 'Backspace') {
    event.preventDefault()
    removeSelected()
    return
  }
  const step = event.shiftKey ? 10 : 1
  const card = selectedCard.value
  if (event.key === 'ArrowLeft') { card.x = Math.max(0, card.x - step); markDirty(); event.preventDefault() }
  if (event.key === 'ArrowRight') { card.x = Math.min(dashboard.value.width - card.w, card.x + step); markDirty(); event.preventDefault() }
  if (event.key === 'ArrowUp') { card.y = Math.max(0, card.y - step); markDirty(); event.preventDefault() }
  if (event.key === 'ArrowDown') { card.y = Math.min(dashboard.value.height - card.h, card.y + step); markDirty(); event.preventDefault() }
}

function beforeUnload(event: BeforeUnloadEvent) {
  if (!dirty.value) return
  event.preventDefault()
  event.returnValue = ''
}

function goBack() {
  router.push('/dashboards')
}

onBeforeRouteLeave(() => {
  if (dirty.value && !confirm(t('有未保存的修改，确定离开？'))) return false
})

watch(showRulers, () => {
  nextTick(fitCanvas)
})

onMounted(() => {
  load()
  window.addEventListener('keydown', onKeydown)
  window.addEventListener('resize', onResize)
  window.addEventListener('beforeunload', beforeUnload)
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKeydown)
  window.removeEventListener('resize', onResize)
  window.removeEventListener('beforeunload', beforeUnload)
  window.removeEventListener('pointermove', onGuidePointerMove)
  if (dataTimer) clearTimeout(dataTimer)
  clearToolbarTimer()
})
</script>

<style scoped>
.designer {
  display: flex;
  flex-direction: column;
  height: 100vh;
  overflow: hidden;
  background: var(--rs-bg-page);
}

.designer-loading {
  position: fixed;
  top: 0;
  left: 0;
  right: 0;
  z-index: 50;
}

.designer-toolbar {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 8px 14px;
  background: var(--rs-surface);
  border-bottom: 1px solid var(--rs-border-light);
  min-height: 58px;
  flex-wrap: wrap;
}

/* Preview: the toolbar can be hidden so the canvas fills the window. */
.toolbar-hidden .designer-toolbar {
  display: none;
}

.preview-edge {
  position: fixed;
  top: 0;
  left: 0;
  right: 0;
  height: 14px;
  z-index: 100;
  cursor: pointer;
}

.preview-edge::after {
  content: '';
  position: absolute;
  inset: 0;
  background: transparent;
  transition: background 0.15s ease;
}

.preview-edge:hover::after {
  background: linear-gradient(to bottom, rgba(var(--rs-teal-600-rgb), 0.28), rgba(var(--rs-teal-600-rgb), 0));
}

.designer-title {
  display: flex;
  flex-direction: column;
  min-width: 160px;
}

.name-field {
  font-size: 1.05rem;
  font-weight: 600;
}

.name-field :deep(input) {
  font-weight: 600;
}

.preview-name {
  font-size: 1.05rem;
  font-weight: 600;
}

.designer-sub {
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.canvas-tabs {
  display: flex;
  gap: 6px;
  align-items: center;
  overflow-x: auto;
  max-width: 46vw;
  padding: 2px;
}

.canvas-tab {
  border: 1px solid var(--rs-border);
  background: var(--rs-surface);
  border-radius: 8px;
  padding: 5px 12px;
  font-size: 13px;
  color: var(--rs-text-regular);
  cursor: pointer;
  white-space: nowrap;
  transition: border-color 0.15s ease, color 0.15s ease, background-color 0.15s ease;
}

.canvas-tab:hover {
  border-color: var(--rs-primary-active);
  color: var(--rs-primary-active);
}

.canvas-tab.active {
  background: var(--rs-primary-deep-2);
  border-color: var(--rs-primary-deep-2);
  color: var(--rs-white);
}

.canvas-tab.add {
  font-weight: 700;
  padding: 5px 10px;
}

.tab-star {
  font-size: 10px;
  opacity: 0.75;
  margin-left: 4px;
}

.designer-body {
  flex: 1 1 auto;
  display: flex;
  min-height: 0;
}

.pa-panel {
  width: 176px;
  flex: 0 0 176px;
  background: var(--rs-surface);
  border-right: 1px solid var(--rs-border-light);
  padding: 14px;
  overflow-y: auto;
}

.panel-title {
  font-size: 13px;
  font-weight: 600;
  color: var(--rs-text-primary);
  margin: 4px 0 10px;
}

.palette-btn {
  width: 100%;
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 10px 12px;
  margin-bottom: 8px;
  border: 1px solid var(--rs-border);
  border-radius: 10px;
  background: var(--rs-surface);
  color: var(--rs-text-primary);
  font-size: 13px;
  cursor: pointer;
  transition: border-color 0.15s ease, color 0.15s ease, background-color 0.15s ease;
  text-align: left;
}

.palette-btn:hover {
  border-color: var(--rs-primary-active);
  color: var(--rs-primary-active);
  background: var(--rs-primary-lighter);
}

.panel-hint {
  margin-top: 12px;
  font-size: 12px;
  line-height: 1.7;
  color: var(--rs-text-secondary);
}

.layout-btn {
  margin-bottom: 2px;
}

.align-grid {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 6px;
  margin-bottom: 4px;
}

.align-grid .v-btn {
  width: 100%;
}

.theme-presets {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-bottom: 4px;
}

.theme-token-row {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-bottom: 6px;
}

.theme-token-label {
  flex: 1 1 auto;
  font-size: 12.5px;
  color: var(--rs-text-regular);
}

.theme-color-input {
  width: 34px;
  height: 24px;
  padding: 0;
  border: 1px solid var(--rs-border);
  border-radius: 6px;
  background: transparent;
  cursor: pointer;
}

.designer-workspace {
  flex: 1 1 auto;
  min-width: 0;
  overflow: auto;
  padding: 36px;
  display: flex;
  align-items: flex-start;
  justify-content: center;
  position: relative;
  background-image: radial-gradient(var(--rs-border) 1px, transparent 1px);
  background-size: 18px 18px;
}

.canvas-stage {
  position: relative;
  flex: 0 0 auto;
}

.canvas-frame {
  position: absolute;
}

.canvas {
  position: relative;
  overflow: hidden;
  border-radius: 12px;
  box-shadow: 0 0 0 1px var(--rs-border-lighter), 0 12px 32px rgba(var(--rs-ink-900-rgb), 0.12);
}

.ruler-corner {
  position: absolute;
  top: 0;
  left: 0;
  z-index: 3;
  background: var(--rs-surface);
  border-right: 1px solid var(--rs-border-light);
  border-bottom: 1px solid var(--rs-border-light);
}

.ruler {
  position: absolute;
  z-index: 2;
  overflow: hidden;
  background: var(--rs-surface);
  user-select: none;
  touch-action: none;
}

.ruler-top {
  top: 0;
  border-bottom: 1px solid var(--rs-border-light);
  cursor: col-resize;
}

.ruler-left {
  left: 0;
  border-right: 1px solid var(--rs-border-light);
  cursor: row-resize;
}

.ruler svg {
  display: block;
}

.ruler line {
  stroke: var(--rs-border);
  stroke-width: 1;
  shape-rendering: crispEdges;
}

.ruler text {
  font-size: 9px;
  fill: var(--rs-text-secondary);
  user-select: none;
}

.guides-layer {
  position: absolute;
  inset: 0;
  z-index: 10000;
  pointer-events: none;
}

.guide-line {
  position: absolute;
  pointer-events: auto;
  touch-action: none;
}

.guide-line.vertical {
  top: 0;
  bottom: 0;
  width: 9px;
  margin-left: -4px;
  cursor: col-resize;
}

.guide-line.horizontal {
  left: 0;
  right: 0;
  height: 9px;
  margin-top: -4px;
  cursor: row-resize;
}

.guide-line::after {
  content: '';
  position: absolute;
  background: var(--rs-danger);
}

.guide-line.vertical::after {
  top: 0;
  bottom: 0;
  left: 4px;
  width: 1px;
}

.guide-line.horizontal::after {
  top: 4px;
  right: 0;
  left: 0;
  height: 1px;
}

.guide-line:hover::after,
.guide-line.active::after {
  background: var(--rs-primary-active);
}

.guide-row {
  display: flex;
  gap: 6px;
  align-items: center;
  margin-bottom: 6px;
}

.guide-kind {
  flex: 0 0 34px;
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.guide-input {
  flex: 1 1 auto;
  margin: 0;
}

.column-checks {
  max-height: 190px;
  padding: 4px 8px;
  overflow-y: auto;
  border: 1px solid var(--rs-border-light);
  border-radius: 8px;
}

.column-checks :deep(.v-label) {
  font-size: 13px;
}

.series-color-row {
  display: flex;
  gap: 8px;
  align-items: center;
  margin-bottom: 6px;
}

.series-color-label {
  flex: 1 1 auto;
  min-width: 0;
  overflow: hidden;
  font-size: 12px;
  color: var(--rs-text-secondary);
  white-space: nowrap;
  text-overflow: ellipsis;
}

.series-color-input {
  flex: 0 0 72px;
  margin: 0;
}

.canvas-card {
  position: absolute;
  cursor: move;
}

.canvas-card.linked {
  cursor: pointer;
}

.canvas-card.selected {
  outline: 2px solid var(--rs-teal-600);
  outline-offset: 1px;
  border-radius: 8px;
}

.canvas-card.selected :deep(.dash-card) {
  box-shadow: none;
}

.handles {
  position: absolute;
  inset: 0;
  pointer-events: none;
}

.handle {
  position: absolute;
  width: 10px;
  height: 10px;
  border: 1.5px solid var(--rs-teal-600);
  background: var(--rs-surface);
  border-radius: 3px;
  pointer-events: auto;
}

.handle.nw { left: -5px; top: -5px; cursor: nwse-resize; }
.handle.n { left: calc(50% - 5px); top: -5px; cursor: ns-resize; }
.handle.ne { right: -5px; top: -5px; cursor: nesw-resize; }
.handle.e { right: -5px; top: calc(50% - 5px); cursor: ew-resize; }
.handle.se { right: -5px; bottom: -5px; cursor: nwse-resize; }
.handle.s { left: calc(50% - 5px); bottom: -5px; cursor: ns-resize; }
.handle.sw { left: -5px; bottom: -5px; cursor: nesw-resize; }
.handle.w { left: -5px; top: calc(50% - 5px); cursor: ew-resize; }

.canvas-empty {
  position: absolute;
  top: 50%;
  left: 50%;
  transform: translate(-50%, -50%);
  color: var(--rs-text-secondary);
  font-size: 14px;
  pointer-events: none;
}

.props-panel {
  width: 300px;
  flex: 0 0 300px;
  display: flex;
  flex-direction: column;
  background: var(--rs-surface);
  border-left: 1px solid var(--rs-border-light);
  min-height: 0;
}

.props-header {
  flex: 0 0 auto;
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 10px 8px 8px 14px;
  border-bottom: 1px solid var(--rs-border-lighter);
}

.props-heading {
  font-size: 13px;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.props-help-btn {
  color: var(--rs-text-secondary);
}

.props-help-card {
  display: flex;
  flex-direction: column;
}

.props-help-title {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12px 12px 6px 16px;
  font-size: 14px;
  font-weight: 600;
}

.props-help-body {
  flex: 1 1 auto;
  max-height: 64vh;
  padding: 2px 16px 14px;
  overflow-y: auto;
  font-size: 12px;
  line-height: 1.65;
  color: var(--rs-text-regular);
}

.props-help-section {
  margin: 12px 0 4px;
  font-size: 12px;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.props-help-section:first-child {
  margin-top: 0;
}

.props-help-list {
  margin: 0;
  padding-left: 16px;
}

.props-help-list li {
  margin-bottom: 4px;
}

.props-help-current {
  margin: 4px 0 4px 16px;
  color: var(--rs-text-secondary);
}

.props-scroll {
  flex: 1 1 auto;
  overflow-y: auto;
  padding: 14px;
}

.prop-type {
  display: inline-block;
  font-size: 12px;
  color: var(--rs-primary-active);
  background: var(--rs-primary-lighter);
  border-radius: 999px;
  padding: 2px 10px;
  margin-bottom: 12px;
}

.prop-field {
  margin-bottom: 10px;
}

.prop-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
  margin-bottom: 10px;
}

.placeholder-row {
  display: grid;
  grid-template-columns: 76px 1fr 76px 28px;
  gap: 6px;
  align-items: center;
  margin-bottom: 6px;
}

.prop-title {
  font-size: 12px;
  font-weight: 600;
  color: var(--rs-text-secondary);
  margin: 16px 0 8px;
  padding-top: 10px;
  border-top: 1px solid var(--rs-border-lighter);
}

.prop-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 2px;
  margin-top: 16px;
  padding-top: 10px;
  border-top: 1px solid var(--rs-border-lighter);
}

.image-preview {
  height: 120px;
  border: 1px dashed var(--rs-border);
  border-radius: 8px;
  overflow: hidden;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--rs-bg-light);
}

.image-preview img {
  max-width: 100%;
  max-height: 100%;
  object-fit: contain;
}

.image-empty {
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.export-mask {
  position: fixed;
  inset: 0;
  z-index: 100;
  background: rgba(var(--rs-ink-900-rgb), 0.32);
  display: flex;
  align-items: center;
  justify-content: center;
}

.export-box {
  background: var(--rs-surface);
  border-radius: 14px;
  padding: 24px 32px;
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 12px;
  font-size: 14px;
  color: var(--rs-text-primary);
  box-shadow: 0 20px 50px rgba(var(--rs-ink-900-rgb), 0.25);
}

.is-preview .designer-workspace {
  padding: 24px;
}

.is-preview .canvas {
  box-shadow: 0 0 0 1px var(--rs-border-lighter), 0 18px 44px rgba(var(--rs-ink-900-rgb), 0.16);
}

@media (max-width: 1100px) {
  .props-panel { width: 260px; flex-basis: 260px; }
  .pa-panel { width: 150px; flex-basis: 150px; }
  .canvas-tabs { max-width: 34vw; }
}
.cross-chip {
  margin-left: 10px;
  max-width: 320px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.cross-chip-note {
  opacity: 0.7;
  font-size: 0.85em;
}
</style>
