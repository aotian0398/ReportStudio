<template>
  <div class="rs-page help-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">使用帮助</h1>
        <p class="rs-page-subtitle">从数据源到成品报告：流程、标签写法、快照对比与常见问题。</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-play-circle-outline" to="/generate">去生成报告</v-btn>
      </div>
    </div>

    <v-row align="start">
      <v-col cols="12" md="3" class="d-none d-md-block">
        <v-card class="help-toc" variant="outlined">
          <v-card-title class="text-subtitle-1">目录</v-card-title>
          <v-list density="compact" nav>
            <v-list-item
              v-for="item in toc"
              :key="item.id"
              :href="'#' + item.id"
              :title="item.title"
              density="compact"
            />
          </v-list>
        </v-card>
      </v-col>

      <v-col cols="12" md="9">
        <v-alert type="info" variant="tonal" density="compact" class="mb-4">
          本页是完整的使用说明。建议先看「快速开始」，需要写模板标签时直接查「模板标签」一节。
        </v-alert>

        <!-- 快速开始 -->
        <v-card id="quickstart" class="help-section" variant="outlined">
          <v-card-title>1. 快速开始</v-card-title>
          <v-card-text>
            <p>一份报告的最小流程是五步：</p>
            <ol class="help-list">
              <li><b>数据源</b>：上传 Excel，或连接 MySQL / SQLite，确认表头与列类型。</li>
              <li><b>度量值</b>：定义要统计的数字，例如送检数、合格率、缺陷数合计。</li>
              <li><b>表格</b>（可选）：把筛选、分组、关联后的结果集保存下来，供模板循环使用。</li>
              <li><b>模板</b>：在 Word / HTML / PPTX 里写标签和图表占位，上传后系统会扫描标签。</li>
              <li><b>生成报告</b>：选模板、勾选输出格式、填写参数和报告期，提交后在「概览」下载。</li>
            </ol>
            <p class="help-tip">
              默认租户自带一套「设备巡检」样例（数据源、度量值、表格、模板），可以直接点「生成报告」体验完整流程。
            </p>
          </v-card-text>
        </v-card>

        <!-- 数据源 -->
        <v-card id="datasource" class="help-section" variant="outlined">
          <v-card-title>2. 数据源</v-card-title>
          <v-card-text>
            <h3>Excel 工作簿</h3>
            <ul class="help-list">
              <li>支持 <code>.xlsx / .xlsm</code>，单文件上限 64 MB。</li>
              <li>可选工作表、表头行（支持多级表头）、数据区域，能自动跳过隐藏行、遇到「合计」行停止。</li>
              <li>「类型覆盖」可以把被 Excel 存成文本的编号/日期强制识别为文本或日期。</li>
              <li>保存前可以点「预览」检查列名和前几行数据。</li>
            </ul>

            <h3>多文件合并</h3>
            <p>
              同一张表被拆成多个文件时，把它们加到「合并文件」里，系统按列名对齐合并；可额外生成「来源文件」列。
              所有文件的表头需要一致。
            </p>

            <h3>数据库</h3>
            <ul class="help-list">
              <li>MySQL / MariaDB：填连接字符串，选择表或直接写查询 SQL；建议使用只读账号。</li>
              <li>SQLite：上传 <code>.db / .sqlite</code> 文件，或使用连接字符串。</li>
              <li>可设置读取行数上限，超大表建议先在 SQL 里过滤。</li>
            </ul>

            <h3>每周/每月换数据</h3>
            <p>
              不需要新建数据源：进入原数据源 → 编辑 → 重新上传文件 → 保存即可。数据源 ID 不变，
              所有度量值、表格继续引用它，无需修改。
            </p>
            <p class="help-tip">
              如果这个数据源配置了「合并文件」，换主文件后记得把旧的合并文件删掉，否则旧数据会被一起合并进来。
              另外，如果新文件的列名或工作表名变了，需要同步修改数据源列映射、度量值和表格字段。
            </p>
          </v-card-text>
        </v-card>

        <!-- 度量值 -->
        <v-card id="metrics" class="help-section" variant="outlined">
          <v-card-title>3. 度量值</v-card-title>
          <v-card-text>
            <h3>聚合方式</h3>
            <ul class="help-list">
              <li><code>count</code> 计数、去重计数；<code>sum</code> 求和；<code>avg</code> 平均。</li>
              <li><code>min</code> / <code>max</code> 最值；<code>concat</code> 串接；<code>first</code> / <code>last</code> 首末条。</li>
              <li>每个度量值可以带筛选条件，例如只统计「检测结论 = 合格」的行。</li>
            </ul>

            <h3>分组与序列</h3>
            <p>
              设置分组字段后会得到一组序列（如按月、按站点），用于图表；<b>序列度量不能用在正文行内标签里</b>。
            </p>

            <h3>表达式（派生指标）</h3>
            <pre v-pre class="help-code">{{m_rate}} 可以用表达式定义：
[m_pass] / [m_total]

[m_pass]、[m_total] 引用其它度量值。出现循环引用时系统会直接报错。</pre>

            <h3>参数</h3>
            <p>筛选值、表达式里可以引用生成时填写的参数：</p>
            <pre v-pre class="help-code">检测日期 &gt;= {{p:startDate}}
管理单位 = {{p:org}}</pre>

            <h3>显示格式</h3>
            <ul class="help-list">
              <li><code>#,##0</code>：带千分位整数；<code>#,##0.00</code>：两位小数。</li>
              <li><code>0.00%</code>：百分比；<code>0.00</code>：普通小数；<code>yyyy-MM-dd</code>：日期。</li>
              <li>格式会同时用于正文标签、表格和图表。</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 表格 -->
        <v-card id="tables" class="help-section" variant="outlined">
          <v-card-title>4. 表格</v-card-title>
          <v-card-text>
            <h3>明细表 / 分组汇总表</h3>
            <ul class="help-list">
              <li><b>明细表</b>：选择字段列 + 筛选 + 排序 + 行数上限。</li>
              <li><b>分组汇总表</b>：指定分组字段，其余列用聚合或表达式；分组字段名就是输出列名。</li>
              <li>可关联多个数据源（内/左/右/全连接），关联条件写 <code>别名.字段</code>。</li>
            </ul>

            <h3>列类型</h3>
            <ul class="help-list">
              <li><code>field</code>：取数据源字段；<code>agg</code>：聚合；<code>expression</code>：按行引用左侧列计算。</li>
              <li>表达式示例：<code v-pre>[合格数] / [送检数]</code>，格式设为 <code>0.00%</code>。</li>
              <li>聚合列可以单独设置列条件，例如只统计合格行。</li>
            </ul>

            <h3>SQL 模式</h3>
            <p>
              勾选要加载的数据源后，直接写 SQL。勾选列表里会显示数据源 ID，
              SQL 中用双引号按 ID 引用，例如 <code v-pre>SELECT * FROM "ds_devices"</code>。
            </p>

            <h3>数字格式</h3>
            <ul class="help-list">
              <li>「数字列默认格式」作用于所有没单独设格式的数字列，SQL 模式也生效。</li>
              <li>列定义里的「格式」只作用于该列，优先级更高。</li>
              <li>默认是 <code>#,##0.##</code>（带千分位）；不想要千分位就填 <code>0.##</code> 或 <code>0</code>。</li>
              <li>表格预览显示的就是格式化后的效果。</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 模板标签 -->
        <v-card id="templates" class="help-section" variant="outlined">
          <v-card-title>5. 模板标签</v-card-title>
          <v-card-text>
            <p>标签可以写在 Word 正文、表格单元格、页眉页脚中；一段文字被 Word 拆成多个 run 也能识别。</p>

            <h3>行内指标</h3>
            <pre v-pre class="help-code">{{m:m_total}}
{{m:m_rate|0.00%}}</pre>
            <ul class="help-list">
              <li><code>m:</code> 后接度量值 ID（也兼容名称）。</li>
              <li><code>|</code> 后是本次显示的格式，省略时使用度量值自身格式。</li>
            </ul>

            <h3>参数与时间</h3>
            <pre v-pre class="help-code">{{p:reportNo}}
{{p:period}}
{{now}}
{{now|yyyy年M月d日}}</pre>

            <h3>表格循环</h3>
            <p>在表格的一行里放循环标签，同一行其它单元格放字段标签：</p>
            <pre v-pre class="help-code">序号：{{#t:tbl_station}}{{t:tbl_station.__index}}
站点：{{t:tbl_station.所属站点}}
送检数：{{t:tbl_station.送检数}}
合格率：{{t:tbl_station.合格率|0.00%}}</pre>
            <ul class="help-list">
              <li><code v-pre>{{#t:表格ID}}</code> 标记模板行，整行按数据行数克隆，模板行本身被移除。</li>
              <li><code v-pre>{{t:表格ID.字段名}}</code> 取当前行字段；<code>__index</code> 是 1 开始的行号。</li>
              <li>查找顺序是「表格」优先于「数据源」，ID 和名称都可以用。</li>
              <li>字段格式可用 <code>|</code> 覆盖：<code v-pre>{{t:tbl_station.送检数|0}}</code>。</li>
            </ul>

            <h3>图表</h3>
            <p>
              把 Word 图表的系列名称改成 <code v-pre>{{m:m_monthly}}</code>，生成时会自动替换分类和数值；
              图表类型、颜色、标签等样式保持不变。
            </p>

            <h3>表格对比列（上一期 / 同比）</h3>
            <p>表格定义里开启「快照对比」后，会按对齐键追加原始值列，后缀可配置：</p>
            <pre v-pre class="help-code">{{t:tbl_station.送检数_上期}}
{{t:tbl_station.送检数_同比}}</pre>
            <p>
              变化量和变化率不需要新语法，用表达式列即可：
              <code v-pre>[送检数] - [送检数_上期]</code>、<code v-pre>[送检数] / [送检数_上期] - 1</code>。
            </p>

            <h3>环比 / 同比标签（DOCX）</h3>
            <pre v-pre class="help-code">本期：{{m:m_total}}
上期：{{prev:m_total}}（变化 {{prevDiff:m_total|+0;-0}}，{{prevPct:m_total|+0.0%;-0.0%}}）
去年同期：{{yoy:m_total}}（同比 {{yoyPct:m_total|+0.0%;-0.0%}}）</pre>
            <ul class="help-list">
              <li><code>prev</code> / <code>yoy</code>：上一期 / 去年同期的值。</li>
              <li><code>prevDiff</code> / <code>yoyDiff</code>：差值；<code>prevPct</code> / <code>yoyPct</code>：变化率。</li>
              <li>都支持 <code>|格式</code>，也支持 <code v-pre>{{prev:m:ID}}</code> 写法。</li>
              <li>图表系列名也可用 <code v-pre>{{prev:m_x}}</code>、<code v-pre>{{yoy:m_x}}</code>、<code v-pre>{{prevDiff:m_x}}</code>。</li>
              <li>找不到快照时输出为空并给出警告，不会编造数字。</li>
            </ul>

            <h3>HTML / PPTX 模板</h3>
            <ul class="help-list">
              <li>HTML：支持 <code v-pre>{{params.x}}</code>、<code v-pre>{{metric.id}}</code>、<code v-pre>{{table.id}}</code>，不支持循环和条件。</li>
              <li>PPTX：文本占位符同 Word；<code v-pre>{{table.id}}</code> 形状会替换成真实表格（最多 50 行）；图表系列同样可绑定度量值。</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 环比同比 -->
        <v-card id="compare" class="help-section" variant="outlined">
          <v-card-title>6. 环比与同比</v-card-title>
          <v-card-text>
            <p>
              每次成功生成报告，系统会按「报告期」保存一份快照（度量值 + 用到的表格）。换了新一期数据后，
              仍然可以引用上一期和去年同期的数字。
            </p>

            <h3>报告期</h3>
            <ul class="help-list">
              <li>生成页可选：日 / 周 / 月 / 季 / 年 / 自定义区间，自动生成 <code>2026-W46</code>、<code>2026-11</code> 这类标签。</li>
              <li>也可以用参数 <code>period</code> 指定，支持 <code>2026-W46</code>、<code>2026-11</code>、<code>2026Q4</code>、<code>2026-11-18~2026-11-24</code> 等写法。</li>
            </ul>

            <h3>自动匹配规则</h3>
            <ul class="help-list">
              <li><b>环比</b>：同模板下，结束日期不晚于本期开始、且开始日期最晚的一份快照。</li>
              <li><b>同比</b>：开始日期最接近「本期开始 − 1 年」、粒度一致、差值不超过一个周期长度。</li>
              <li>同一期重跑不会拿自己做对比。</li>
              <li>也可以在下拉框里手动指定对比快照；任务结果会回显实际对比的期次。</li>
            </ul>

            <v-alert type="warning" variant="tonal" density="compact" class="my-3">
              顺序很重要：<b>先生成本期报告（自动保存快照），再替换数据源文件</b>。
              如果先换文件，本期数字就无法再算出来。
            </v-alert>

            <p>
              启用功能之前的历史期没有快照，所以第一年的同比会为空。如果保留了旧 Excel，
              可以按历史期把数据源指向旧文件各生成一次来补齐。
            </p>
          </v-card-text>
        </v-card>

        <!-- 生成与下载 -->
        <v-card id="generate" class="help-section" variant="outlined">
          <v-card-title>7. 生成与下载</v-card-title>
          <v-card-text>
            <ul class="help-list">
              <li>选择模板和输出格式（可多选）：DOCX / PDF / HTML / PPTX。</li>
              <li>填写参数 JSON，例如 <code v-pre>{"reportNo":"R-2026-46","org":"浦东"}</code>。</li>
              <li>选择报告期和对比快照（可选），提交后任务在后台渲染。</li>
              <li>任务完成会显示警告（例如缺少参数、标签未找到、快照缺失），请先看警告再下载。</li>
              <li>下载链接带签名和有效期，默认 60 分钟；过期后回「概览」重新获取。</li>
              <li>生成的报告默认保留 30 天，上传文件保留 7 天，可在配置里调整。</li>
            </ul>

            <h3>PDF 说明</h3>
            <p>
              PDF 需要服务器上有 Microsoft Word（Windows）或 LibreOffice（Linux），
              优先用 Word，失败时自动尝试 LibreOffice。两者都没有时请改为生成 DOCX。
            </p>

            <h3>格式对应关系</h3>
            <ul class="help-list">
              <li>Word 模板：输出 DOCX / PDF；如果同时勾 HTML，会得到一个参数与警告的摘要页。</li>
              <li>HTML 模板：只能输出 HTML。</li>
              <li>PPTX 模板：只能输出 PPTX。</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 看板 -->
        <v-card id="dashboards" class="help-section" variant="outlined">
          <v-card-title>8. 看板设计</v-card-title>
          <v-card-text>
            <p>入口：顶部导航「看板」→ 新建看板，或打开已有看板继续设计。</p>

            <h3>画布与卡片</h3>
            <ul class="help-list">
              <li>一张看板可以有多张画布，用顶部标签切换；点「＋」新增画布。</li>
              <li>画布尺寸在右侧「画布设置」里修改，整张看板共用一套尺寸；可设置背景色和起始画布。</li>
              <li>左侧添加卡片：数字 / 图表 / 表格 / 文本 / 图像。</li>
              <li>拖动卡片移动，拖动四角缩放；右侧面板可以精确输入位置、尺寸、圆角、阴影等。</li>
            </ul>

            <h3>卡片类型</h3>
            <ul class="help-list">
              <li><b>数字卡片</b>：绑定标量度量值，可设置格式、前后缀、数值字号和颜色。</li>
              <li><b>图表卡片</b>：绑定分组序列度量值，支持柱状图、折线图、面积图、饼图、环形图。</li>
              <li><b>表格卡片</b>：绑定表格，设置最大行数和字号。</li>
              <li><b>文本卡片</b>：静态文本，支持字号、颜色、加粗、斜体、对齐。</li>
              <li><b>图像卡片</b>：上传 PNG / JPG / GIF / WEBP（≤ 12 MB），可选裁剪填满或完整显示。</li>
            </ul>

            <h3>画布跳转</h3>
            <p>
              在卡片属性的「点击跳转到画布」里选择目标画布。预览和导出的 HTML 中，点击该卡片就会切换到目标画布。
            </p>

            <h3>预览与导出</h3>
            <ul class="help-list">
              <li>右上角「预览」会隐藏编辑面板，按实际效果浏览并测试画布跳转。</li>
              <li><b>当前画布 · HTML</b>：单页离线文件，图片内嵌为 base64，可直接发给别人打开。</li>
              <li><b>全部画布 · HTML</b>：带画布导航的多页文件。</li>
              <li><b>当前画布 · PDF</b>：需要服务器安装 Chromium / Edge / Chrome（可配置 <code>Pdf:ChromiumPath</code>），按画布像素尺寸输出单页 PDF。</li>
              <li>导出前会自动保存；有未保存修改时离开编辑器会提示确认。</li>
            </ul>

            <p class="help-tip">
              数字卡片只能绑定标量度量值；图表卡片需要带分组字段的序列度量值。绑定不匹配时卡片会直接显示原因。
            </p>
          </v-card-text>
        </v-card>

        <!-- 租户与成员 -->
        <v-card id="tenants" class="help-section" variant="outlined">
          <v-card-title>9. 租户与成员</v-card-title>
          <v-card-text>
            <p>每个客户是一个独立租户，数据源、度量值、表格、模板、看板、任务和快照都互相隔离。</p>

            <h3>自助注册</h3>
            <ul class="help-list">
              <li>第一个注册账号是平台管理员，加入默认示例租户。</li>
              <li>之后每个新注册账号会自动创建一个独立租户，注册者成为该租户的<b>所有者</b>，默认不带样例数据。</li>
              <li>平台管理员可以在后台新建租户，或通过配置 <code>Tenancy:SeedNewTenants</code> 让新租户自带样例。</li>
            </ul>

            <h3>成员邀请</h3>
            <ul class="help-list">
              <li>所有者进入「系统 → 租户成员」，输入对方<b>已注册的邮箱</b>即可加入。</li>
              <li>被邀请人登录后，在顶部租户菜单切换到该租户即可访问数据。</li>
              <li>所有者可以修改成员角色或移除成员；至少保留一个所有者。</li>
            </ul>

            <h3>角色与切换</h3>
            <ul class="help-list">
              <li><b>所有者</b>：管理成员、重命名租户，并拥有全部数据权限。</li>
              <li><b>成员</b>：查看和编辑该租户的全部数据，不能管理成员。</li>
              <li>一个账号可以属于多个租户，顶部显示当前租户；点击可切换，切换后页面会重新加载。</li>
            </ul>

            <p class="help-tip">
              同一租户内的成员共享数据；如果两个人需要完全隔离的数据，应分别创建/使用不同租户。
            </p>
          </v-card-text>
        </v-card>

        <!-- FAQ -->
        <v-card id="faq" class="help-section" variant="outlined">
          <v-card-title>10. 常见问题</v-card-title>
          <v-card-text>
            <h3>新账号为什么会看到设备巡检样例？</h3>
            <p>
              只有<b>平台初始化时创建的默认租户</b>带设备巡检样例。自助注册的每个新账号会创建自己的独立租户，
              默认是空的；平台管理员可以通过 <code>Tenancy:SeedNewTenants</code> 让新租户也带样例。
            </p>

            <h3>换了数据源文件，为什么数字没变？</h3>
            <p>
              确认保存的是原来的数据源（ID 未变），并检查文件修改时间；系统按文件修改时间缓存。
              如果配置了合并文件，旧文件可能还在参与合并。
            </p>

            <h3>同比/环比为空？</h3>
            <ul class="help-list">
              <li>这一期之前没有快照（功能启用得晚，或历史期没生成过）。</li>
              <li>报告期没填或无法解析，快照无法按日期匹配。</li>
              <li>任务警告里会说明「未找到上一期/去年同期快照」。</li>
            </ul>

            <h3>PDF 生成失败？</h3>
            <p>Linux 上安装 LibreOffice（<code>libreoffice-writer</code>）；Windows 上安装 Word。也可以先只生成 DOCX。</p>

            <h3>上传的 Excel 超过 64 MB？</h3>
            <p>先在 Excel 里拆分或删除无用列/行；服务端上限由部署配置决定。</p>

            <h3>账号与权限</h3>
            <ul class="help-list">
              <li>第一个注册的账号是平台管理员，可以管理租户与用户（禁用/启用、重置密码）。</li>
              <li>每个账号注册时自动拥有自己的租户，并成为所有者；可以通过「租户成员」邀请其它已注册账号。</li>
              <li>同一租户的成员共享数据；不同租户之间完全隔离。账号可在顶部切换已加入的租户。</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 联系 -->
        <v-card id="contact" class="help-section" variant="outlined">
          <v-card-title>11. 联系支持</v-card-title>
          <v-card-text>
            <p>遇到问题请联系平台管理员：</p>
            <p class="help-contact">
              微信：<b>aotian0398</b><br />
              QQ：<b>284207417</b>
            </p>
            <p class="help-tip">
              反馈时请附上：任务 ID、模板名称、页面上的错误提示或任务警告文本，便于快速定位。
            </p>
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>
  </div>
</template>

<script setup lang="ts">
const toc = [
  { id: 'quickstart', title: '快速开始' },
  { id: 'datasource', title: '数据源' },
  { id: 'metrics', title: '度量值' },
  { id: 'tables', title: '表格' },
  { id: 'templates', title: '模板标签' },
  { id: 'compare', title: '环比与同比' },
  { id: 'generate', title: '生成与下载' },
  { id: 'dashboards', title: '看板设计' },
  { id: 'tenants', title: '租户与成员' },
  { id: 'faq', title: '常见问题' },
  { id: 'contact', title: '联系支持' },
]
</script>

<style scoped>
.help-page {
  scroll-behavior: smooth;
}

.help-toc {
  position: sticky;
  top: 84px;
}

.help-section {
  margin-bottom: 16px;
  scroll-margin-top: 84px;
}

.help-section :deep(.v-card-title) {
  font-size: 1.05rem;
  font-weight: 600;
}

.help-section :deep(h3) {
  font-size: 0.95rem;
  font-weight: 600;
  margin: 18px 0 8px;
}

.help-section :deep(h3:first-child) {
  margin-top: 0;
}

.help-list {
  padding-left: 20px;
  line-height: 1.9;
}

.help-list li {
  margin-bottom: 4px;
}

.help-code {
  margin: 8px 0 12px;
  padding: 12px 14px;
  border-radius: 8px;
  overflow: auto;
  font-family: 'Sarasa Mono SC', 'Microsoft YaHei UI', 'MS Gothic', monospace;
  font-size: 13px;
  line-height: 1.6;
  background: rgba(var(--v-theme-on-surface), 0.06);
}

.help-tip {
  margin-top: 10px;
  padding: 10px 12px;
  border-left: 3px solid rgb(var(--v-theme-primary));
  border-radius: 4px;
  background: rgba(var(--v-theme-primary), 0.08);
  color: rgba(var(--v-theme-on-surface), 0.82);
  font-size: 0.875rem;
}

.help-contact {
  font-size: 1rem;
  line-height: 1.9;
}

code {
  font-family: 'Sarasa Mono SC', 'Microsoft YaHei UI', 'MS Gothic', monospace;
  font-size: 0.86em;
  padding: 1px 5px;
  border-radius: 4px;
  background: rgba(var(--v-theme-on-surface), 0.08);
}
</style>
