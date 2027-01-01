# Fluent color icons

These assets come from [Microsoft Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons), licensed under MIT.

Pinned upstream commit: `acc9fdaa5aa29883ff9acf9b5c944c18d2eb7331` (original 4 assets pinned from `463d58b8186f874ab2f51cf0a08b4ff5097c912f`).

## Core application icons

| Application use | Upstream asset |
| --- | --- |
| ScanColorIcon | `Scan Type/SVG/ic_fluent_scan_type_24_color.svg` |
| SettingsColorIcon | `Settings/SVG/ic_fluent_settings_24_color.svg` |
| BookOpenColorIcon | `Book Open/SVG/ic_fluent_book_open_24_color.svg` |
| InfoColorIcon | `Info/SVG/ic_fluent_info_24_filled.svg` |
| UpdateAvailableColorIcon | Application-drawn green circle with white upward arrow |

## Expanded 24px color icon collection

| Resource key | Upstream asset (`assets/...`) |
| --- | --- |
| AgentsColorIcon | `Agents/SVG/ic_fluent_agents_24_color.svg` |
| ArrowSquareDownColorIcon | `Arrow Square Down/SVG/ic_fluent_arrow_square_down_24_color.svg` |
| ArrowSyncColorIcon | `Arrow Sync/SVG/ic_fluent_arrow_sync_24_color.svg` |
| ArrowTrendingLinesColorIcon | `Arrow Trending Lines/SVG/ic_fluent_arrow_trending_lines_24_color.svg` |
| BookDatabaseColorIcon | `Book Database/SVG/ic_fluent_book_database_24_color.svg` |
| BookStarColorIcon | `Book Star/SVG/ic_fluent_book_star_24_color.svg` |
| BookmarkColorIcon | `Bookmark/SVG/ic_fluent_bookmark_24_color.svg` |
| BotSparkleColorIcon | `Bot Sparkle/SVG/ic_fluent_bot_sparkle_24_color.svg` |
| CameraColorIcon | `Camera/SVG/ic_fluent_camera_24_color.svg` |
| ChatColorIcon | `Chat/SVG/ic_fluent_chat_24_color.svg` |
| ChatMultipleColorIcon | `Chat Multiple/SVG/ic_fluent_chat_multiple_24_color.svg` |
| ContentViewColorIcon | `Content View/SVG/ic_fluent_content_view_24_color.svg` |
| DataLineColorIcon | `Data Line/SVG/ic_fluent_data_line_24_color.svg` |
| DatabaseColorIcon | `Database/SVG/ic_fluent_database_24_color.svg` |
| DesignIdeasColorIcon | `Design Ideas/SVG/ic_fluent_design_ideas_24_color.svg` |
| DocumentFolderColorIcon | `Document Folder/SVG/ic_fluent_document_folder_24_color.svg` |
| DocumentTextColorIcon | `Document Text/SVG/ic_fluent_document_text_24_color.svg` |
| EditColorIcon | `Edit/SVG/ic_fluent_edit_24_color.svg` |
| FormColorIcon | `Form/SVG/ic_fluent_form_24_color.svg` |
| GaugeColorIcon | `Gauge/SVG/ic_fluent_gauge_24_color.svg` |
| GlobeColorIcon | `Globe/SVG/ic_fluent_globe_24_color.svg` |
| HeadphonesColorIcon | `Headphones/SVG/ic_fluent_headphones_24_color.svg` |
| ImageColorIcon | `Image/SVG/ic_fluent_image_24_color.svg` |
| ImageOffColorIcon | `Image Off/SVG/ic_fluent_image_off_24_color.svg` |
| LaptopColorIcon | `Laptop/SVG/ic_fluent_laptop_24_color.svg` |
| LightbulbFilamentColorIcon | `Lightbulb Filament/SVG/ic_fluent_lightbulb_filament_24_color.svg` |
| LinkMultipleColorIcon | `Link Multiple/SVG/ic_fluent_link_multiple_24_color.svg` |
| ListBarColorIcon | `List Bar/SVG/ic_fluent_list_bar_24_color.svg` |
| LockShieldColorIcon | `Lock Shield/SVG/ic_fluent_lock_shield_24_color.svg` |
| MegaphoneLoudColorIcon | `Megaphone Loud/SVG/ic_fluent_megaphone_loud_24_color.svg` |
| OptionsColorIcon | `Options/SVG/ic_fluent_options_24_color.svg` |
| PaintBrushColorIcon | `Paint Brush/SVG/ic_fluent_paint_brush_24_color.svg` |
| PuzzlePieceColorIcon | `Puzzle Piece/SVG/ic_fluent_puzzle_piece_24_color.svg` |
| SearchVisualColorIcon | `Search Visual/SVG/ic_fluent_search_visual_24_color.svg` |
| SlideTextSparkleColorIcon | `Slide Text Sparkle/SVG/ic_fluent_slide_text_sparkle_24_color.svg` |
| TextBulletListSquareColorIcon | `Text Bullet List Square/SVG/ic_fluent_text_bullet_list_square_24_color.svg` |
| TextEditStyleColorIcon | `Text Edit Style/SVG/ic_fluent_text_edit_style_24_color.svg` |
| VideoColorIcon | `Video/SVG/ic_fluent_video_24_color.svg` |
| WeatherSunnyLowColorIcon | `Weather Sunny Low/SVG/ic_fluent_weather_sunny_low_24_color.svg` |
| WrenchScrewdriverColorIcon | `Wrench Screwdriver/SVG/ic_fluent_wrench_screwdriver_24_color.svg` |

The original SVG files are retained here. `Themes/FluentColorIcons.xaml` translates their paths, shapes, transforms, and absolute linear/radial gradients to frozen WPF `DrawingImage` resources. The transparent 24 x 24 drawing preserves the original viewport, and the resources remain vector-based at every DPI. The settings gear adds a blue center to match the Windows Settings visual style. The information icon uses the upstream filled geometry with a blue gradient and white information glyph matching the scan icon's palette.

Inline monochrome `<Path>` vectors in `SupportCompanion.xaml`, `SupportWindow.xaml`, `PhrasePopup.xaml`, and `OverlayRecommendationBanner.xaml` also use upstream Fluent UI System Icons regular/filled 24px geometry (`Drink Coffee`, `Checkmark`, `Dismiss`, `Speaker 2`, `Add`, `Text Align Right`).

The license is copied alongside the application when building and publishing.
