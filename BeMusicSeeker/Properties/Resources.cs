using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;
using BeMusicSeeker.Models.Localization;

namespace BeMusicSeeker.Properties;

[GeneratedCode("System.Resources.Tools.StronglyTypedResourceBuilder", "15.0.0.0")]
[DebuggerNonUserCode]
[CompilerGenerated]
public class Resources
{
    private static ResourceManager resourceMan;

    private static CultureInfo resourceCulture;

    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public static ResourceManager ResourceManager
    {
        get
        {
            if (resourceMan == null)
            {
                resourceMan = new JsonBackedResourceManager("BeMusicSeeker.Properties.Resources", typeof(Resources).Assembly);
            }
            return resourceMan;
        }
    }

    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public static CultureInfo Culture
    {
        get
        {
            return resourceCulture;
        }
        set
        {
            resourceCulture = value;
        }
    }

    /// <summary>日付未選択時の案内です。</summary>
    public static string DatePicker_choose_date => ResourceManager.GetString("DatePicker_choose_date", resourceCulture);

    /// <summary>日付のカレンダーを開く操作の説明です。</summary>
    public static string DatePicker_open_calendar => ResourceManager.GetString("DatePicker_open_calendar", resourceCulture);

    /// <summary>カレンダーを前の期間へ送る操作の説明です。</summary>
    public static string DatePicker_previous_period => ResourceManager.GetString("DatePicker_previous_period", resourceCulture);

    /// <summary>カレンダーを次の期間へ送る操作の説明です。</summary>
    public static string DatePicker_next_period => ResourceManager.GetString("DatePicker_next_period", resourceCulture);

    /// <summary>カレンダーの月・年表示を切り替える操作の説明です。</summary>
    public static string DatePicker_change_period => ResourceManager.GetString("DatePicker_change_period", resourceCulture);

    /// <summary>インストール設定のセクション見出しです。</summary>
    public static string Settings_install_destination_section => ResourceManager.GetString("Settings_install_destination_section", resourceCulture);

    /// <summary>インストール設定のセクション見出しです。</summary>
    public static string Settings_install_import_section => ResourceManager.GetString("Settings_install_import_section", resourceCulture);

    /// <summary>インストール設定のセクション見出しです。</summary>
    public static string Settings_install_estimation_section => ResourceManager.GetString("Settings_install_estimation_section", resourceCulture);

    /// <summary>インストール設定のセクション見出しです。</summary>
    public static string Settings_install_file_handling_section => ResourceManager.GetString("Settings_install_file_handling_section", resourceCulture);

    /// <summary>インストール設定の説明文です。</summary>
    public static string Settings_install_file_handling_description => ResourceManager.GetString("Settings_install_file_handling_description", resourceCulture);

    /// <summary>インストール設定のセクション見出しです。</summary>
    public static string Settings_install_confirmation_section => ResourceManager.GetString("Settings_install_confirmation_section", resourceCulture);

    /// <summary>インストール設定の説明文です。</summary>
    public static string Details_test_download_and_install_description => ResourceManager.GetString("Details_test_download_and_install_description", resourceCulture);

    /// <summary>インストール設定の説明文です。</summary>
    public static string Details_test_smart_component_overwrite_description => ResourceManager.GetString("Details_test_smart_component_overwrite_description", resourceCulture);

    /// <summary>インストール設定の説明文です。</summary>
    public static string Details_test_keep_smart_overwrite_protected_by_rename_description => ResourceManager.GetString("Details_test_keep_smart_overwrite_protected_by_rename_description", resourceCulture);

    /// <summary>インストール設定の説明文です。</summary>
    public static string Details_test_delete_pending_source_after_install_description => ResourceManager.GetString("Details_test_delete_pending_source_after_install_description", resourceCulture);

    /// <summary>インストール設定の説明文です。</summary>
    public static string Details_show_diag_new_install_description => ResourceManager.GetString("Details_show_diag_new_install_description", resourceCulture);

    /// <summary>保留譜面の操作バーに表示する推定の短縮名です。</summary>
    public static string Pending_install_estimate => ResourceManager.GetString("Pending_install_estimate", resourceCulture);

    /// <summary>保留譜面の操作バーに表示するクリアの短縮名です。</summary>
    public static string Pending_install_clear => ResourceManager.GetString("Pending_install_clear", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_label => ResourceManager.GetString("Startup_sort_cache_label", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_description => ResourceManager.GetString("Startup_sort_cache_description", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_none => ResourceManager.GetString("Startup_sort_cache_none", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_basic => ResourceManager.GetString("Startup_sort_cache_basic", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_standard => ResourceManager.GetString("Startup_sort_cache_standard", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_all => ResourceManager.GetString("Startup_sort_cache_all", resourceCulture);

    /// <summary>起動時のソートキャッシュ準備範囲の表示文言です。</summary>
    public static string Startup_sort_cache_invalid => ResourceManager.GetString("Startup_sort_cache_invalid", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesUnusedDefinitions => ResourceManager.GetString("ChartPropertiesUnusedDefinitions", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesUndefinedReferences => ResourceManager.GetString("ChartPropertiesUndefinedReferences", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesUnusedDescription => ResourceManager.GetString("ChartPropertiesUnusedDescription", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesUndefinedDescription => ResourceManager.GetString("ChartPropertiesUndefinedDescription", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesBmsonUnusedDescription => ResourceManager.GetString("ChartPropertiesBmsonUnusedDescription", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesBmsonUndefinedDescription => ResourceManager.GetString("ChartPropertiesBmsonUndefinedDescription", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartProperties => ResourceManager.GetString("ChartProperties", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesPath => ResourceManager.GetString("ChartPropertiesPath", resourceCulture);

    /// <summary>通常参照の問題と正常状態を含む任意画像全定義をまとめる欄名です。</summary>
    public static string ChartPropertiesIssues => ResourceManager.GetString("ChartPropertiesIssues", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesFailed => ResourceManager.GetString("ChartPropertiesFailed", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesMissing => ResourceManager.GetString("ChartPropertiesMissing", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesInvalidPath => ResourceManager.GetString("ChartPropertiesInvalidPath", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesUnsupported => ResourceManager.GetString("ChartPropertiesUnsupported", resourceCulture);

    /// <summary>譜面プロパティの表示文言です。</summary>
    public static string ChartPropertiesCp932Unsupported => ResourceManager.GetString("ChartPropertiesCp932Unsupported", resourceCulture);

    public static string Msg_warn_preview_temporary_files_remain => ResourceManager.GetString("Msg_warn_preview_temporary_files_remain", resourceCulture);

    public static string Lr2_song_db_sync_stage_queued => ResourceManager.GetString("Lr2_song_db_sync_stage_queued", resourceCulture);

    public static string Lr2_song_db_sync_stage_chart_info_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_chart_info_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_type_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_song_type_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_level_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_level_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_location_update => ResourceManager.GetString("Lr2_song_db_sync_stage_song_location_update", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_removal => ResourceManager.GetString("Lr2_song_db_sync_stage_song_removal", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_encoding_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_song_encoding_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_preparing => ResourceManager.GetString("Lr2_song_db_sync_stage_preparing", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_materialization => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_materialization", resourceCulture);

    public static string Lr2_song_db_sync_stage_builtin_folder_preparation => ResourceManager.GetString("Lr2_song_db_sync_stage_builtin_folder_preparation", resourceCulture);

    public static string Lr2_song_db_sync_stage_chart_info_hydration => ResourceManager.GetString("Lr2_song_db_sync_stage_chart_info_hydration", resourceCulture);

    public static string Lr2_song_db_sync_stage_input_surface => ResourceManager.GetString("Lr2_song_db_sync_stage_input_surface", resourceCulture);

    public static string Lr2_song_db_sync_stage_compatibility_projection_index => ResourceManager.GetString("Lr2_song_db_sync_stage_compatibility_projection_index", resourceCulture);

    public static string Lr2_song_db_sync_stage_chart_info_resolver_snapshot => ResourceManager.GetString("Lr2_song_db_sync_stage_chart_info_resolver_snapshot", resourceCulture);

    public static string Lr2_song_db_sync_stage_folder_projection_preparation => ResourceManager.GetString("Lr2_song_db_sync_stage_folder_projection_preparation", resourceCulture);

    public static string Lr2_song_db_sync_stage_directory_metadata => ResourceManager.GetString("Lr2_song_db_sync_stage_directory_metadata", resourceCulture);

    public static string Lr2_song_db_sync_stage_normal_folder_roots => ResourceManager.GetString("Lr2_song_db_sync_stage_normal_folder_roots", resourceCulture);

    public static string Lr2_song_db_sync_stage_normal_folders => ResourceManager.GetString("Lr2_song_db_sync_stage_normal_folders", resourceCulture);

    public static string Lr2_song_db_sync_stage_lr2folder_files => ResourceManager.GetString("Lr2_song_db_sync_stage_lr2folder_files", resourceCulture);

    public static string Lr2_song_db_sync_stage_folder_projection_candidates => ResourceManager.GetString("Lr2_song_db_sync_stage_folder_projection_candidates", resourceCulture);

    public static string Lr2_song_db_sync_stage_custom_folder_rows => ResourceManager.GetString("Lr2_song_db_sync_stage_custom_folder_rows", resourceCulture);

    public static string Lr2_song_db_sync_stage_custom_folder_parents => ResourceManager.GetString("Lr2_song_db_sync_stage_custom_folder_parents", resourceCulture);

    public static string Lr2_song_db_sync_stage_folder_projection_validation => ResourceManager.GetString("Lr2_song_db_sync_stage_folder_projection_validation", resourceCulture);

    public static string Lr2_song_db_sync_stage_folder_existing_rows => ResourceManager.GetString("Lr2_song_db_sync_stage_folder_existing_rows", resourceCulture);

    public static string Lr2_song_db_sync_stage_folder_reconciliation => ResourceManager.GetString("Lr2_song_db_sync_stage_folder_reconciliation", resourceCulture);

    public static string Lr2_song_db_sync_stage_folder_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_folder_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_rows_preparation => ResourceManager.GetString("Lr2_song_db_sync_stage_song_rows_preparation", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_rows => ResourceManager.GetString("Lr2_song_db_sync_stage_song_rows", resourceCulture);

    public static string Lr2_song_db_sync_stage_song_rows_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_song_rows_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_final_validation => ResourceManager.GetString("Lr2_song_db_sync_stage_final_validation", resourceCulture);

    public static string Lr2_song_db_sync_stage_sync_state_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_sync_state_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_source_stale => ResourceManager.GetString("Lr2_song_db_sync_stage_source_stale", resourceCulture);

    public static string Lr2_song_db_sync_saved_position => ResourceManager.GetString("Lr2_song_db_sync_saved_position", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_projection => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_projection", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_output_discovery => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_output_discovery", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_files => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_files", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_output_cleanup => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_output_cleanup", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_directory_metadata => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_directory_metadata", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_state_saving => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_state_saving", resourceCulture);

    public static string Lr2_song_db_sync_stage_playlist_result_preparation => ResourceManager.GetString("Lr2_song_db_sync_stage_playlist_result_preparation", resourceCulture);

    public static string Add => ResourceManager.GetString("Add", resourceCulture);

    public static string Add_ignore => ResourceManager.GetString("Add_ignore", resourceCulture);


    public static string AddDate => ResourceManager.GetString("AddDate", resourceCulture);

    public static string Advanced_settings => ResourceManager.GetString("Advanced_settings", resourceCulture);

    public static string Settings_window_title => ResourceManager.GetString("Settings_window_title", resourceCulture);

    public static string Advanced_features => ResourceManager.GetString("Advanced_features", resourceCulture);

    public static string Appearance => ResourceManager.GetString("Appearance", resourceCulture);

    public static string Appearance_font => ResourceManager.GetString("Appearance_font", resourceCulture);

    public static string Appearance_table_font => ResourceManager.GetString("Appearance_table_font", resourceCulture);

    public static string Appearance_font_default => ResourceManager.GetString("Appearance_font_default", resourceCulture);

    public static string Appearance_table => ResourceManager.GetString("Appearance_table", resourceCulture);

    public static string Appearance_table_font_size => ResourceManager.GetString("Appearance_table_font_size", resourceCulture);

    public static string Appearance_table_header_height => ResourceManager.GetString("Appearance_table_header_height", resourceCulture);

    public static string Appearance_table_reset_defaults => ResourceManager.GetString("Appearance_table_reset_defaults", resourceCulture);

    public static string Appearance_table_row_height => ResourceManager.GetString("Appearance_table_row_height", resourceCulture);

    public static string Appearance_theme => ResourceManager.GetString("Appearance_theme", resourceCulture);

    public static string Appearance_theme_dark => ResourceManager.GetString("Appearance_theme_dark", resourceCulture);

    public static string Appearance_theme_light => ResourceManager.GetString("Appearance_theme_light", resourceCulture);

    public static string Appearance_theme_sepia => ResourceManager.GetString("Appearance_theme_sepia", resourceCulture);

    public static string Appearance_theme_frost => ResourceManager.GetString("Appearance_theme_frost", resourceCulture);

    public static string Appearance_theme_neon_violet => ResourceManager.GetString("Appearance_theme_neon_violet", resourceCulture);

    public static string Appearance_theme_green_terminal => ResourceManager.GetString("Appearance_theme_green_terminal", resourceCulture);

    public static string Appearance_theme_amber_terminal => ResourceManager.GetString("Appearance_theme_amber_terminal", resourceCulture);

    public static string Appearance_theme_oled_black => ResourceManager.GetString("Appearance_theme_oled_black", resourceCulture);

    public static string Appearance_theme_deep_sea => ResourceManager.GetString("Appearance_theme_deep_sea", resourceCulture);

    /// <summary>外観設定のテーマ一覧に表示するヴァンパイアレッドの名前を取得します。</summary>
    public static string Appearance_theme_vampire_red => ResourceManager.GetString("Appearance_theme_vampire_red", resourceCulture);

    public static string Appearance_theme_dos_blue => ResourceManager.GetString("Appearance_theme_dos_blue", resourceCulture);

    public static string Artist => ResourceManager.GetString("Artist", resourceCulture);

    public static string Auto => ResourceManager.GetString("Auto", resourceCulture);

    public static string Backup => ResourceManager.GetString("Backup", resourceCulture);

    public static string Backup_and_restore => ResourceManager.GetString("Backup_and_restore", resourceCulture);

    public static string Backup_desc => ResourceManager.GetString("Backup_desc", resourceCulture);

    public static string Backup_lr2backup_optimize => ResourceManager.GetString("Backup_lr2backup_optimize", resourceCulture);

    public static string Backup_lr2backup_saveto => ResourceManager.GetString("Backup_lr2backup_saveto", resourceCulture);

    public static string Backup_numgen => ResourceManager.GetString("Backup_numgen", resourceCulture);

    public static string Backup_playlist => ResourceManager.GetString("Backup_playlist", resourceCulture);

    public static string Backup_restore_playlist => ResourceManager.GetString("Backup_restore_playlist", resourceCulture);

    public static string Backup_unistall => ResourceManager.GetString("Backup_unistall", resourceCulture);

    public static string Backup_unistall_desc => ResourceManager.GetString("Backup_unistall_desc", resourceCulture);

    public static string Batch_rename_folders => ResourceManager.GetString("Batch_rename_folders", resourceCulture);

    public static string Browse => ResourceManager.GetString("Browse", resourceCulture);

    public static string Cancel => ResourceManager.GetString("Cancel", resourceCulture);

    /// <summary>確認ダイアログで了承を表すボタン文言です。</summary>
    public static string DialogButtonOk => ResourceManager.GetString(nameof(DialogButtonOk), resourceCulture);

    /// <summary>確認ダイアログで肯定を表すボタン文言です。</summary>
    public static string DialogButtonYes => ResourceManager.GetString(nameof(DialogButtonYes), resourceCulture);

    /// <summary>確認ダイアログで否定を表すボタン文言です。</summary>
    public static string DialogButtonNo => ResourceManager.GetString(nameof(DialogButtonNo), resourceCulture);

    public static string Close => ResourceManager.GetString("Close", resourceCulture);


    public static string Change_stage_file => ResourceManager.GetString("Change_stage_file", resourceCulture);

    public static string Clear_all => ResourceManager.GetString("Clear_all", resourceCulture);

    public static string Clear_estimation => ResourceManager.GetString("Clear_estimation", resourceCulture);

    public static string Clear_reinstall_estimation => ResourceManager.GetString("Clear_reinstall_estimation", resourceCulture);

    public static string Confirm => ResourceManager.GetString("Confirm", resourceCulture);

    public static string Convert_to_audio_file => ResourceManager.GetString("Convert_to_audio_file", resourceCulture);

    public static string Converting => ResourceManager.GetString("Converting", resourceCulture);

    public static string Create_new => ResourceManager.GetString("Create_new", resourceCulture);

    public static string Create_new_folder => ResourceManager.GetString("Create_new_folder", resourceCulture);

    public static string Custom_folder => ResourceManager.GetString("Custom_folder", resourceCulture);

    public static string CustomFolder => ResourceManager.GetString("CustomFolder", resourceCulture);

    public static string Daily => ResourceManager.GetString("Daily", resourceCulture);

    public static string Delete_from_list => ResourceManager.GetString("Delete_from_list", resourceCulture);

    public static string Delete_pending_installed_only_packages_permanently => ResourceManager.GetString("Delete_pending_installed_only_packages_permanently", resourceCulture);

    public static string Overwrite_pending_installed_only_packages_resources => ResourceManager.GetString("Overwrite_pending_installed_only_packages_resources", resourceCulture);

    public static string Details => ResourceManager.GetString("Details", resourceCulture);

    public static string Details_message_diag => ResourceManager.GetString("Details_message_diag", resourceCulture);

    public static string Details_initialization_settings => ResourceManager.GetString("Details_initialization_settings", resourceCulture);

    public static string Details_lr2_integration_settings => ResourceManager.GetString("Details_lr2_integration_settings", resourceCulture);

    public static string Details_show_diag_chartview => ResourceManager.GetString("Details_show_diag_chartview", resourceCulture);

    public static string Details_show_diag_diff_install => ResourceManager.GetString("Details_show_diag_diff_install", resourceCulture);

    public static string Details_show_diag_duplicate_file_check => ResourceManager.GetString("Details_show_diag_duplicate_file_check", resourceCulture);

    public static string Details_show_diag_recommend => ResourceManager.GetString("Details_show_diag_recommend", resourceCulture);

    public static string Details_test_download_and_install => ResourceManager.GetString("Details_test_download_and_install", resourceCulture);

    /// <summary>新規判定の保留用途と手動のインストール先推定を説明します。</summary>
    public static string Details_test_keep_installable_pending_description => ResourceManager.GetString("Details_test_keep_installable_pending_description", resourceCulture);

    public static string Details_test_keep_installable_pending => ResourceManager.GetString("Details_test_keep_installable_pending", resourceCulture);

    /// <summary>同率候補の自動確定と、既所持譜面を手掛かりにした絞込みを説明します。</summary>
    public static string Details_auto_apply_ambiguous_install_destination_description => ResourceManager.GetString("Details_auto_apply_ambiguous_install_destination_description", resourceCulture);

    public static string Details_auto_apply_ambiguous_install_destination => ResourceManager.GetString("Details_auto_apply_ambiguous_install_destination", resourceCulture);

    /// <summary>取り込み後の自動推定で確定した保留を導入する設定名です。</summary>
    public static string Details_auto_install_after_automatic_estimation => ResourceManager.GetString("Details_auto_install_after_automatic_estimation", resourceCulture);

    /// <summary>自動導入の対象、確認省略、上書きと元削除の設定を説明します。</summary>
    public static string Details_auto_install_after_automatic_estimation_description => ResourceManager.GetString("Details_auto_install_after_automatic_estimation_description", resourceCulture);

    /// <summary>後段の自動導入候補のうち、競合・取消で未開始となった件数を表示します。</summary>
    public static string PackageInstallReport_Unprocessed => ResourceManager.GetString("PackageInstallReport_Unprocessed", resourceCulture);

    /// <summary>取り込み用一時入力の回収失敗を、削除できなかった対象パスとともに表示します。</summary>
    public static string PackageInstallReport_InputCleanupFailure => ResourceManager.GetString("PackageInstallReport_InputCleanupFailure", resourceCulture);

    public static string Details_update_lr2ir_ranking_cache_on_startup => ResourceManager.GetString("Details_update_lr2ir_ranking_cache_on_startup", resourceCulture);

    public static string Details_test_notcheck_playlists => ResourceManager.GetString("Details_test_notcheck_playlists", resourceCulture);

    /// <summary>
    /// 通常インストール後に元パッケージを削除する設定項目の表示文言を取得します。
    /// </summary>
    public static string Details_test_delete_pending_source_after_install => ResourceManager.GetString("Details_test_delete_pending_source_after_install", resourceCulture);

    public static string Details_test_startup_select_install_pending => ResourceManager.GetString("Details_test_startup_select_install_pending", resourceCulture);

    public static string Details_test_smart_component_overwrite => ResourceManager.GetString("Details_test_smart_component_overwrite", resourceCulture);

    public static string Details_test_keep_smart_overwrite_protected_by_rename => ResourceManager.GetString("Details_test_keep_smart_overwrite_protected_by_rename", resourceCulture);

    public static string Details_scan_bms_files_on_startup => ResourceManager.GetString("Details_scan_bms_files_on_startup", resourceCulture);

    public static string Msg_confirm_disable_startup_file_scan => ResourceManager.GetString("Msg_confirm_disable_startup_file_scan", resourceCulture);

    public static string Msg_confirm_skip_init_playlist_load => ResourceManager.GetString("Msg_confirm_skip_init_playlist_load", resourceCulture);

    /// <summary>起動後に順位と順位データの更新日を取り込む設定の確認文言を取得します。</summary>
    public static string Msg_confirm_enable_lr2ir_ranking_cache_startup_update => ResourceManager.GetString("Msg_confirm_enable_lr2ir_ranking_cache_startup_update", resourceCulture);

    public static string Audio => ResourceManager.GetString("Audio", resourceCulture);

    public static string Device => ResourceManager.GetString("Device", resourceCulture);

    public static string Device_setting => ResourceManager.GetString("Device_setting", resourceCulture);

    public static string Device_setting_buffersize => ResourceManager.GetString("Device_setting_buffersize", resourceCulture);

    public static string Device_setting_desc1 => ResourceManager.GetString("Device_setting_desc1", resourceCulture);

    public static string Device_setting_desc2 => ResourceManager.GetString("Device_setting_desc2", resourceCulture);

    public static string Device_setting_device => ResourceManager.GetString("Device_setting_device", resourceCulture);

    public static string Device_setting_driver => ResourceManager.GetString("Device_setting_driver", resourceCulture);

    public static string Device_setting_format => ResourceManager.GetString("Device_setting_format", resourceCulture);

    public static string Device_setting_lowlatency => ResourceManager.GetString("Device_setting_lowlatency", resourceCulture);

    public static string Device_setting_lowlatency_desc => ResourceManager.GetString("Device_setting_lowlatency_desc", resourceCulture);

    public static string Device_setting_resampling_quality => ResourceManager.GetString("Device_setting_resampling_quality", resourceCulture);

    public static string Device_setting_resampling_quality_desc => ResourceManager.GetString("Device_setting_resampling_quality_desc", resourceCulture);

    public static string Device_setting_resampling_parallelism => ResourceManager.GetString("Device_setting_resampling_parallelism", resourceCulture);

    public static string Device_setting_resampling_parallelism_desc => ResourceManager.GetString("Device_setting_resampling_parallelism_desc", resourceCulture);

    public static string Error_InvalidAudioResamplingQuality => ResourceManager.GetString("Error_InvalidAudioResamplingQuality", resourceCulture);

    public static string Error_InvalidAudioMixerThreadCount => ResourceManager.GetString("Error_InvalidAudioMixerThreadCount", resourceCulture);

    public static string Device_setting_samplerate => ResourceManager.GetString("Device_setting_samplerate", resourceCulture);

    public static string Device_setting_test => ResourceManager.GetString("Device_setting_test", resourceCulture);

    public static string Device_setting_volume => ResourceManager.GetString("Device_setting_volume", resourceCulture);

    public static string AudioConversionRangeFailureFormat => ResourceManager.GetString("AudioConversionRangeFailureFormat", resourceCulture);

    public static string AudioConversionRangeFailureImpossibleFormat => ResourceManager.GetString("AudioConversionRangeFailureImpossibleFormat", resourceCulture);

    public static string AudioResamplingQualityOptionFormat => ResourceManager.GetString("AudioResamplingQualityOptionFormat", resourceCulture);

    public static string AudioMixerThreadCountDefaultOptionFormat => ResourceManager.GetString("AudioMixerThreadCountDefaultOptionFormat", resourceCulture);

    public static string AudioConversionOtherFailureFormat => ResourceManager.GetString("AudioConversionOtherFailureFormat", resourceCulture);

    public static string AudioConversionOtherFailuresRemainingFormat => ResourceManager.GetString("AudioConversionOtherFailuresRemainingFormat", resourceCulture);

    public static string AudioConversionOmittedSourcesFormat => ResourceManager.GetString("AudioConversionOmittedSourcesFormat", resourceCulture);

    public static string AudioConversionOmittedSourcesRemainingFormat => ResourceManager.GetString("AudioConversionOmittedSourcesRemainingFormat", resourceCulture);

    public static string AudioConversionStageStoppingPlayback => ResourceManager.GetString("AudioConversionStageStoppingPlayback", resourceCulture);

    public static string AudioConversionStageAnalyzing => ResourceManager.GetString("AudioConversionStageAnalyzing", resourceCulture);

    public static string AudioConversionStageLoadingSources => ResourceManager.GetString("AudioConversionStageLoadingSources", resourceCulture);

    public static string AudioConversionStageSynthesizing => ResourceManager.GetString("AudioConversionStageSynthesizing", resourceCulture);

    public static string AudioConversionStageWriting => ResourceManager.GetString("AudioConversionStageWriting", resourceCulture);

    public static string AudioConversionEncoderUnavailableConfirmFormat => ResourceManager.GetString("AudioConversionEncoderUnavailableConfirmFormat", resourceCulture);

    public static string AudioConversionOutputFormatFormat => ResourceManager.GetString("AudioConversionOutputFormatFormat", resourceCulture);

    public static string Diff_URL => ResourceManager.GetString("Diff_URL", resourceCulture);

    public static string Directory => ResourceManager.GetString("Directory", resourceCulture);

    public static string DirPath_BMS => ResourceManager.GetString("DirPath_BMS", resourceCulture);

    public static string Standalone_BMSDirectories => ResourceManager.GetString("Standalone_BMSDirectories", resourceCulture);

    public static string Add_BMSDirectory => ResourceManager.GetString("Add_BMSDirectory", resourceCulture);

    public static string Remove_BMSDirectory => ResourceManager.GetString("Remove_BMSDirectory", resourceCulture);

    public static string DirPath_LR2 => ResourceManager.GetString("DirPath_LR2", resourceCulture);

    public static string Download => ResourceManager.GetString("Download", resourceCulture);

    public static string Error => ResourceManager.GetString("Error", resourceCulture);

    public static string Error_InvalidStandaloneBmsRootPaths => ResourceManager.GetString("Error_InvalidStandaloneBmsRootPaths", resourceCulture);

    public static string Error_Lr2IncompatibleBmsRootPath => ResourceManager.GetString("Error_Lr2IncompatibleBmsRootPath", resourceCulture);

    public static string Error_InvalidBmsInstallDir => ResourceManager.GetString("Error_InvalidBmsInstallDir", resourceCulture);

    public static string Confirm_RestartForOperationModeChange => ResourceManager.GetString("Confirm_RestartForOperationModeChange", resourceCulture);

    public static string Error_RestartApplicationFailed => ResourceManager.GetString("Error_RestartApplicationFailed", resourceCulture);

    public static string Estimate_install_loc_keep_unrelated => ResourceManager.GetString("Estimate_install_loc_keep_unrelated", resourceCulture);

    public static string Details_install_destination_min_audio_health => ResourceManager.GetString("Details_install_destination_min_audio_health", resourceCulture);

    public static string Details_install_destination_min_audio_health_description => ResourceManager.GetString("Details_install_destination_min_audio_health_description", resourceCulture);

    public static string Details_install_destination_min_audio_health_invalid => ResourceManager.GetString("Details_install_destination_min_audio_health_invalid", resourceCulture);

    public static string Details_auto_new_install_min_audio_health => ResourceManager.GetString("Details_auto_new_install_min_audio_health", resourceCulture);

    public static string Details_auto_new_install_min_audio_health_description => ResourceManager.GetString("Details_auto_new_install_min_audio_health_description", resourceCulture);

    public static string Details_auto_new_install_min_audio_health_invalid => ResourceManager.GetString("Details_auto_new_install_min_audio_health_invalid", resourceCulture);

    public static string Warning_InstallEstimationUnrelated => ResourceManager.GetString("Warning_InstallEstimationUnrelated", resourceCulture);

    public static string Warning_InstallEstimationMetadataUnavailable => ResourceManager.GetString("Warning_InstallEstimationMetadataUnavailable", resourceCulture);

    public static string WarningDigest_InstallEstimationUnrelated => ResourceManager.GetString("WarningDigest_InstallEstimationUnrelated", resourceCulture);

    public static string WarningDigest_InstallEstimationMetadataUnavailable => ResourceManager.GetString("WarningDigest_InstallEstimationMetadataUnavailable", resourceCulture);
    public static string Settings_sound_set_directories => ResourceManager.GetString("Settings_sound_set_directories", resourceCulture);
    public static string Settings_sound_set_directories_description => ResourceManager.GetString("Settings_sound_set_directories_description", resourceCulture);
    public static string Warning_InstallEstimationSoundSet => ResourceManager.GetString("Warning_InstallEstimationSoundSet", resourceCulture);
    public static string WarningDigest_InstallEstimationSoundSet => ResourceManager.GetString("WarningDigest_InstallEstimationSoundSet", resourceCulture);
    public static string Error_SoundSetDirectoryNotInBmsDirectories => ResourceManager.GetString("Error_SoundSetDirectoryNotInBmsDirectories", resourceCulture);
    public static string Warn_SoundSetDirectoryRelocationFailed => ResourceManager.GetString("Warn_SoundSetDirectoryRelocationFailed", resourceCulture);

    public static string Estimate_install_loc => ResourceManager.GetString("Estimate_install_loc", resourceCulture);


    public static string Estimate_reinstall_loc => ResourceManager.GetString("Estimate_reinstall_loc", resourceCulture);

    public static string Exclusive => ResourceManager.GetString("Exclusive", resourceCulture);

    public static string Export => ResourceManager.GetString("Export", resourceCulture);

    public static string Failure => ResourceManager.GetString("Failure", resourceCulture);

    public static string File => ResourceManager.GetString("File", resourceCulture);

    public static string File_scan => ResourceManager.GetString("File_scan", resourceCulture);

    public static string FilePath_configXml => ResourceManager.GetString("FilePath_configXml", resourceCulture);

    public static string FileDialogFilter_scoreDB => ResourceManager.GetString("FileDialogFilter_scoreDB", resourceCulture);

    public static string FilePath_scoreDB => ResourceManager.GetString("FilePath_scoreDB", resourceCulture);

    public static string FilePath_beatoraja_table => ResourceManager.GetString("FilePath_beatoraja_table", resourceCulture);

    public static string FilePath_beatoraja_root => ResourceManager.GetString("FilePath_beatoraja_root", resourceCulture);

    public static string Beatoraja_player => ResourceManager.GetString("Beatoraja_player", resourceCulture);

    public static string Import_beatoraja_table_urls_button => ResourceManager.GetString("Import_beatoraja_table_urls_button", resourceCulture);

    public static string Register_beatoraja_bmt_urls => ResourceManager.GetString("Register_beatoraja_bmt_urls", resourceCulture);

    public static string Keep_beatoraja_bmt_files_when_output_disabled => ResourceManager.GetString("Keep_beatoraja_bmt_files_when_output_disabled", resourceCulture);

    public static string Beatoraja_bmt_hash_output_mode => ResourceManager.GetString("Beatoraja_bmt_hash_output_mode", resourceCulture);

    public static string Beatoraja_bmt_hash_output_original => ResourceManager.GetString("Beatoraja_bmt_hash_output_original", resourceCulture);

    public static string Beatoraja_bmt_hash_output_fill_missing => ResourceManager.GetString("Beatoraja_bmt_hash_output_fill_missing", resourceCulture);

    public static string Beatoraja_bmt_hash_output_prefer_sha256_only => ResourceManager.GetString("Beatoraja_bmt_hash_output_prefer_sha256_only", resourceCulture);

    public static string Confirm_import_beatoraja_table_urls => ResourceManager.GetString("Confirm_import_beatoraja_table_urls", resourceCulture);

    public static string Confirm_enable_beatoraja_bmt_output_before_table_url_import => ResourceManager.GetString("Confirm_enable_beatoraja_bmt_output_before_table_url_import", resourceCulture);

    public static string Beatoraja_table_url_import_no_urls => ResourceManager.GetString("Beatoraja_table_url_import_no_urls", resourceCulture);

    public static string Beatoraja_table_url_import_already_running => ResourceManager.GetString("Beatoraja_table_url_import_already_running", resourceCulture);

    public static string FilePath_songDB => ResourceManager.GetString("FilePath_songDB", resourceCulture);

    public static string FilePath_StageFile => ResourceManager.GetString("FilePath_StageFile", resourceCulture);

    public static string Fix_character_encoding => ResourceManager.GetString("Fix_character_encoding", resourceCulture);

    public static string Fix_installed_loc => ResourceManager.GetString("Fix_installed_loc", resourceCulture);

    public static string Fixed => ResourceManager.GetString("Fixed", resourceCulture);

    public static string Encoding_ChineseSimplified_GB2312 => ResourceManager.GetString("Encoding_ChineseSimplified_GB2312", resourceCulture);

    public static string Encoding_ChineseTraditional_Big5 => ResourceManager.GetString("Encoding_ChineseTraditional_Big5", resourceCulture);

    public static string Encoding_Japanese_ShiftJIS => ResourceManager.GetString("Encoding_Japanese_ShiftJIS", resourceCulture);

    public static string Encoding_Korean_KS_C_5601_1987 => ResourceManager.GetString("Encoding_Korean_KS_C_5601_1987", resourceCulture);

    public static string Encoding_UTF8 => ResourceManager.GetString("Encoding_UTF8", resourceCulture);

    public static string Folder => ResourceManager.GetString("Folder", resourceCulture);

    public static string Force_install => ResourceManager.GetString("Force_install", resourceCulture);

    public static string Full_scan_check => ResourceManager.GetString("Full_scan_check", resourceCulture);

    public static string Full_scan_all_charts => ResourceManager.GetString("Full_scan_all_charts", resourceCulture);

    public static string Wav_missing => ResourceManager.GetString("Wav_missing", resourceCulture);

    public static string General => ResourceManager.GetString("General", resourceCulture);

    public static string Ignore_list => ResourceManager.GetString("Ignore_list", resourceCulture);

    public static string Import => ResourceManager.GetString("Import", resourceCulture);

    public static string Information => ResourceManager.GetString("Information", resourceCulture);

    public static string InitialSetupLanguageDialogTitle => ResourceManager.GetString("InitialSetupLanguageDialogTitle", resourceCulture);

    public static string InitialSetupLanguageDialogContinue => ResourceManager.GetString("InitialSetupLanguageDialogContinue", resourceCulture);

    public static string Init_column_setting => ResourceManager.GetString("Init_column_setting", resourceCulture);

    public static string Drop_install_queue_label_format => ResourceManager.GetString("Drop_install_queue_label_format", resourceCulture);

    public static string Drop_install_queue_extracting_sub_label_format => ResourceManager.GetString("Drop_install_queue_extracting_sub_label_format", resourceCulture);

    public static string Install_estimation_label_format => ResourceManager.GetString("Install_estimation_label_format", resourceCulture);

    public static string Playlist_url_download_progress_label_format => ResourceManager.GetString("Playlist_url_download_progress_label_format", resourceCulture);


    public static string Playlist_external_package_lookup_progress_label_format => ResourceManager.GetString("Playlist_external_package_lookup_progress_label_format", resourceCulture);

    /// <summary>収集の入手先照会の段階です。</summary>
    public static string Playlist_collection_lookup => ResourceManager.GetString("Playlist_collection_lookup", resourceCulture);

    /// <summary>収集した入力の導入先を推定する段階です。</summary>
    public static string Playlist_collection_estimate => ResourceManager.GetString("Playlist_collection_estimate", resourceCulture);

    /// <summary>収集した譜面を導入する段階です。</summary>
    public static string Playlist_collection_install => ResourceManager.GetString("Playlist_collection_install", resourceCulture);

    /// <summary>収集の転送で受信量と既知の総量を MiB で示します。</summary>
    public static string Playlist_collection_download_known => ResourceManager.GetString("Playlist_collection_download_known", resourceCulture);

    /// <summary>収集の転送で総量が不明な場合に、受信量を MiB で示します。</summary>
    public static string Playlist_collection_download_unknown => ResourceManager.GetString("Playlist_collection_download_unknown", resourceCulture);

    /// <summary>自動収集の対象譜面数と、所持済み・導入・保留・未取得・取消の件数です。</summary>
    public static string Msg_PlaylistCollectionResultCounts => ResourceManager.GetString("Msg_PlaylistCollectionResultCounts", resourceCulture);

    /// <summary>自動収集で選択外の作品に確定した件数です。</summary>
    public static string Msg_PlaylistCollectionResultAdditional => ResourceManager.GetString("Msg_PlaylistCollectionResultAdditional", resourceCulture);

    /// <summary>自動収集で未取得となった譜面の内訳です。</summary>
    public static string Msg_PlaylistCollectionResultMissing => ResourceManager.GetString("Msg_PlaylistCollectionResultMissing", resourceCulture);

    /// <summary>自動収集中に停止した取得元の一覧です。</summary>
    public static string Msg_PlaylistCollectionResultStoppedHosts => ResourceManager.GetString("Msg_PlaylistCollectionResultStoppedHosts", resourceCulture);

    /// <summary>自動収集中に作品の導入に失敗したことを示します。</summary>
    public static string Msg_PlaylistCollectionResultInstallFailed => ResourceManager.GetString("Msg_PlaylistCollectionResultInstallFailed", resourceCulture);

    public static string Playlist_sync_progress_label_format => ResourceManager.GetString("Playlist_sync_progress_label_format", resourceCulture);

    public static string Playlist_sync_progress_single_label => ResourceManager.GetString("Playlist_sync_progress_single_label", resourceCulture);

    public static string Beatoraja_bmt_export_progress_label_format => ResourceManager.GetString("Beatoraja_bmt_export_progress_label_format", resourceCulture);

    public static string Beatoraja_bmt_export_progress_single_label => ResourceManager.GetString("Beatoraja_bmt_export_progress_single_label", resourceCulture);

    public static string Custom_folder_output_progress_label_format => ResourceManager.GetString("Custom_folder_output_progress_label_format", resourceCulture);

    public static string Custom_folder_output_progress_single_label => ResourceManager.GetString("Custom_folder_output_progress_single_label", resourceCulture);

    public static string Custom_folder_db_sync_progress_single_label => ResourceManager.GetString("Custom_folder_db_sync_progress_single_label", resourceCulture);

    public static string Playlist_import_progress_label_format => ResourceManager.GetString("Playlist_import_progress_label_format", resourceCulture);

    public static string Playlist_import_progress_single_label => ResourceManager.GetString("Playlist_import_progress_single_label", resourceCulture);

    public static string Playlist_import_progress_phase_load_tables => ResourceManager.GetString("Playlist_import_progress_phase_load_tables", resourceCulture);

    public static string Playlist_import_progress_phase_check_duplicates => ResourceManager.GetString("Playlist_import_progress_phase_check_duplicates", resourceCulture);

    public static string Playlist_import_progress_phase_register_playlists => ResourceManager.GetString("Playlist_import_progress_phase_register_playlists", resourceCulture);

    public static string Playlist_import_progress_phase_update_references => ResourceManager.GetString("Playlist_import_progress_phase_update_references", resourceCulture);

    public static string Playlist_import_progress_phase_finish => ResourceManager.GetString("Playlist_import_progress_phase_finish", resourceCulture);

    public static string Beatoraja_table_url_import_progress_label_format => ResourceManager.GetString("Beatoraja_table_url_import_progress_label_format", resourceCulture);

    public static string Beatoraja_table_url_import_progress_single_label => ResourceManager.GetString("Beatoraja_table_url_import_progress_single_label", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_check_urls => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_check_urls", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_load_tables => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_load_tables", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_restore_bmt => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_restore_bmt", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_register_playlists => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_register_playlists", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_update_references => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_update_references", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_apply_bmt_sort => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_apply_bmt_sort", resourceCulture);

    public static string Beatoraja_table_url_import_progress_phase_finish => ResourceManager.GetString("Beatoraja_table_url_import_progress_phase_finish", resourceCulture);

    public static string Statusbar_progress_startup => ResourceManager.GetString("Statusbar_progress_startup", resourceCulture);

    public static string Statusbar_progress_reload_files => ResourceManager.GetString("Statusbar_progress_reload_files", resourceCulture);

    public static string Statusbar_progress_reload_tables => ResourceManager.GetString("Statusbar_progress_reload_tables", resourceCulture);

    public static string Statusbar_progress_reload_scores => ResourceManager.GetString("Statusbar_progress_reload_scores", resourceCulture);

    public static string Statusbar_progress_full_reinitialize => ResourceManager.GetString("Statusbar_progress_full_reinitialize", resourceCulture);

    public static string Statusbar_progress_phase_library_db_load => ResourceManager.GetString("Statusbar_progress_phase_library_db_load", resourceCulture);

    public static string Statusbar_progress_phase_file_enumeration => ResourceManager.GetString("Statusbar_progress_phase_file_enumeration", resourceCulture);

    public static string Statusbar_progress_phase_file_diff => ResourceManager.GetString("Statusbar_progress_phase_file_diff", resourceCulture);

    public static string Statusbar_progress_phase_ui_prepare => ResourceManager.GetString("Statusbar_progress_phase_ui_prepare", resourceCulture);

    public static string Statusbar_progress_phase_playlist_ref => ResourceManager.GetString("Statusbar_progress_phase_playlist_ref", resourceCulture);

    public static string Statusbar_progress_phase_maintenance => ResourceManager.GetString("Statusbar_progress_phase_maintenance", resourceCulture);

    public static string Statusbar_progress_phase_installable_maintenance => ResourceManager.GetString("Statusbar_progress_phase_installable_maintenance", resourceCulture);

    public static string Statusbar_progress_phase_score_hydration => ResourceManager.GetString("Statusbar_progress_phase_score_hydration", resourceCulture);

    public static string Statusbar_progress_phase_ranking_refresh => ResourceManager.GetString("Statusbar_progress_phase_ranking_refresh", resourceCulture);

    public static string Statusbar_progress_phase_chart_info => ResourceManager.GetString("Statusbar_progress_phase_chart_info", resourceCulture);

    public static string Statusbar_progress_phase_chart_info_load => ResourceManager.GetString("Statusbar_progress_phase_chart_info_load", resourceCulture);

    public static string Statusbar_progress_phase_background => ResourceManager.GetString("Statusbar_progress_phase_background", resourceCulture);

    public static string Statusbar_progress_phase_lr2_song_db_sync => ResourceManager.GetString("Statusbar_progress_phase_lr2_song_db_sync", resourceCulture);

    public static string Lr2_song_db_sync_status_needed => ResourceManager.GetString("Lr2_song_db_sync_status_needed", resourceCulture);

    public static string Lr2_song_db_sync_status_running => ResourceManager.GetString("Lr2_song_db_sync_status_running", resourceCulture);

    public static string Lr2_song_db_sync_status_completed => ResourceManager.GetString("Lr2_song_db_sync_status_completed", resourceCulture);

    public static string Lr2_song_db_sync_status_failed => ResourceManager.GetString("Lr2_song_db_sync_status_failed", resourceCulture);

    public static string Lr2_song_db_sync_status_incomplete => ResourceManager.GetString("Lr2_song_db_sync_status_incomplete", resourceCulture);

    public static string Lr2_song_db_sync_retry => ResourceManager.GetString("Lr2_song_db_sync_retry", resourceCulture);

    public static string Lr2_song_db_sync_data_resync => ResourceManager.GetString("Lr2_song_db_sync_data_resync", resourceCulture);

    /// <summary>LR2のフォルダ表示を修復する手動再同期の用途を示す常設説明を取得します。</summary>
    public static string Lr2_song_db_sync_data_resync_description => ResourceManager.GetString("Lr2_song_db_sync_data_resync_description", resourceCulture);

    /// <summary>生成情報の全件再作成と譜面由来レベルへの復元を説明する確認文を取得します。</summary>
    public static string Msg_confirm_lr2_song_db_sync_data_resync => ResourceManager.GetString("Msg_confirm_lr2_song_db_sync_data_resync", resourceCulture);

    public static string Lr2_play_history_schema_label => ResourceManager.GetString("Lr2_play_history_schema_label", resourceCulture);

    public static string Lr2_play_history_schema_install => ResourceManager.GetString("Lr2_play_history_schema_install", resourceCulture);

    public static string Lr2_play_history_schema_repair => ResourceManager.GetString("Lr2_play_history_schema_repair", resourceCulture);

    public static string Lr2_play_history_schema_install_or_repair => ResourceManager.GetString("Lr2_play_history_schema_install_or_repair", resourceCulture);

    public static string Lr2_play_history_schema_uninstall => ResourceManager.GetString("Lr2_play_history_schema_uninstall", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_title => ResourceManager.GetString("Lr2_play_history_schema_uninstall_title", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_desc => ResourceManager.GetString("Lr2_play_history_schema_uninstall_desc", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_score_db => ResourceManager.GetString("Lr2_play_history_schema_uninstall_score_db", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_mode => ResourceManager.GetString("Lr2_play_history_schema_uninstall_mode", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_triggers_only => ResourceManager.GetString("Lr2_play_history_schema_uninstall_triggers_only", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_tables_and_triggers => ResourceManager.GetString("Lr2_play_history_schema_uninstall_tables_and_triggers", resourceCulture);

    public static string Lr2_play_history_schema_uninstall_warning => ResourceManager.GetString("Lr2_play_history_schema_uninstall_warning", resourceCulture);

    public static string Lr2_play_history_schema_status_unknown => ResourceManager.GetString("Lr2_play_history_schema_status_unknown", resourceCulture);

    public static string Lr2_play_history_schema_status_installed => ResourceManager.GetString("Lr2_play_history_schema_status_installed", resourceCulture);

    public static string Lr2_play_history_schema_status_not_installed => ResourceManager.GetString("Lr2_play_history_schema_status_not_installed", resourceCulture);

    public static string Lr2_play_history_schema_status_repairable => ResourceManager.GetString("Lr2_play_history_schema_status_repairable", resourceCulture);

    public static string Lr2_play_history_schema_status_manual_repair_required => ResourceManager.GetString("Lr2_play_history_schema_status_manual_repair_required", resourceCulture);

    public static string Lr2_play_history_schema_status_unreadable => ResourceManager.GetString("Lr2_play_history_schema_status_unreadable", resourceCulture);

    public static string Lr2_play_history_schema_status_skipped_profile => ResourceManager.GetString("Lr2_play_history_schema_status_skipped_profile", resourceCulture);

    public static string Lr2_play_history_schema_message_skipped_profile => ResourceManager.GetString("Lr2_play_history_schema_message_skipped_profile", resourceCulture);

    public static string Lr2_play_history_schema_message_score_db_path_not_configured => ResourceManager.GetString("Lr2_play_history_schema_message_score_db_path_not_configured", resourceCulture);

    public static string Lr2_play_history_schema_message_score_db_file_not_found => ResourceManager.GetString("Lr2_play_history_schema_message_score_db_file_not_found", resourceCulture);

    public static string Lr2_play_history_schema_message_install_or_repair_failed_format => ResourceManager.GetString("Lr2_play_history_schema_message_install_or_repair_failed_format", resourceCulture);

    public static string Lr2_play_history_schema_message_uninstall_failed_format => ResourceManager.GetString("Lr2_play_history_schema_message_uninstall_failed_format", resourceCulture);

    public static string Lr2_play_history_schema_message_base_schema_incompatible => ResourceManager.GetString("Lr2_play_history_schema_message_base_schema_incompatible", resourceCulture);

    public static string Lr2_play_history_schema_message_object_name_collision => ResourceManager.GetString("Lr2_play_history_schema_message_object_name_collision", resourceCulture);

    public static string Lr2_play_history_schema_message_table_columns_incompatible => ResourceManager.GetString("Lr2_play_history_schema_message_table_columns_incompatible", resourceCulture);

    public static string Lr2_play_history_schema_message_partial_schema_manual_action_required => ResourceManager.GetString("Lr2_play_history_schema_message_partial_schema_manual_action_required", resourceCulture);

    public static string Lr2_play_history_schema_message_not_installed => ResourceManager.GetString("Lr2_play_history_schema_message_not_installed", resourceCulture);

    public static string Lr2_play_history_schema_message_installed => ResourceManager.GetString("Lr2_play_history_schema_message_installed", resourceCulture);

    public static string Lr2_play_history_schema_message_install_or_repair_available => ResourceManager.GetString("Lr2_play_history_schema_message_install_or_repair_available", resourceCulture);

    public static string Play_history_tree_root => ResourceManager.GetString("Play_history_tree_root", resourceCulture);

    public static string Play_history_period_all => ResourceManager.GetString("Play_history_period_all", resourceCulture);

    public static string Play_history_period_today => ResourceManager.GetString("Play_history_period_today", resourceCulture);

    public static string Play_history_period_yesterday => ResourceManager.GetString("Play_history_period_yesterday", resourceCulture);

    public static string Play_history_period_recent_7_days => ResourceManager.GetString("Play_history_period_recent_7_days", resourceCulture);

    public static string Play_history_period_recent_30_days => ResourceManager.GetString("Play_history_period_recent_30_days", resourceCulture);

    public static string Play_history_period_archive => ResourceManager.GetString("Play_history_period_archive", resourceCulture);

    /// <summary>履歴の取得失敗を、正常な0件の集計と区別する案内。</summary>
    public static string Play_history_read_failed => ResourceManager.GetString("Play_history_read_failed", resourceCulture);

    public static string Play_history_period_diagnostics => ResourceManager.GetString("Play_history_period_diagnostics", resourceCulture);


    public static string Play_history_summary_judge_count => ResourceManager.GetString("Play_history_summary_judge_count", resourceCulture);

    public static string Play_history_summary_play_count => ResourceManager.GetString("Play_history_summary_play_count", resourceCulture);

    public static string Play_history_summary_playtime => ResourceManager.GetString("Play_history_summary_playtime", resourceCulture);

    public static string Play_history_summary_score_update => ResourceManager.GetString("Play_history_summary_score_update", resourceCulture);

    public static string Play_history_summary_bp_update => ResourceManager.GetString("Play_history_summary_bp_update", resourceCulture);

    public static string Play_history_summary_combo_update => ResourceManager.GetString("Play_history_summary_combo_update", resourceCulture);

    public static string Play_history_summary_clear_update => ResourceManager.GetString("Play_history_summary_clear_update", resourceCulture);

    /// <summary>そのプレイのクリアランプを示す履歴列と表示メニューの見出しです。</summary>
    public static string Play_history_column_play_clear => ResourceManager.GetString("Play_history_column_play_clear", resourceCulture);

    /// <summary>そのプレイのBPを示す履歴列と表示メニューの見出しです。</summary>
    public static string Play_history_column_play_bp => ResourceManager.GetString("Play_history_column_play_bp", resourceCulture);

    /// <summary>そのプレイの最大コンボを示す履歴列と表示メニューの見出しです。</summary>
    public static string Play_history_column_play_combo => ResourceManager.GetString("Play_history_column_play_combo", resourceCulture);

    public static string Play_history_display_target_set_format => ResourceManager.GetString("Play_history_display_target_set_format", resourceCulture);

    public static string Play_history_display_target_folder_only_set_format => ResourceManager.GetString("Play_history_display_target_folder_only_set_format", resourceCulture);

    public static string Play_history_folder_display_preset => ResourceManager.GetString("Play_history_folder_display_preset", resourceCulture);

    public static string Play_history_folder_display_preset_name => ResourceManager.GetString("Play_history_folder_display_preset_name", resourceCulture);

    public static string Play_history_folder_display_preset_search => ResourceManager.GetString("Play_history_folder_display_preset_search", resourceCulture);

    public static string Play_history_folder_display_preset_playlists => ResourceManager.GetString("Play_history_folder_display_preset_playlists", resourceCulture);

    public static string Play_history_folder_display_preset_edit => ResourceManager.GetString("Play_history_folder_display_preset_edit", resourceCulture);

    public static string Play_history_folder_display_preset_default_name => ResourceManager.GetString("Play_history_folder_display_preset_default_name", resourceCulture);

    public static string Play_history_folder_display_preset_desc => ResourceManager.GetString("Play_history_folder_display_preset_desc", resourceCulture);

    public static string Error_PlayHistoryFolderPresetNameEmpty => ResourceManager.GetString("Error_PlayHistoryFolderPresetNameEmpty", resourceCulture);

    public static string Error_PlayHistoryFolderPresetDuplicateName => ResourceManager.GetString("Error_PlayHistoryFolderPresetDuplicateName", resourceCulture);

    public static string Error_PlayHistoryFolderPresetNoPlaylist => ResourceManager.GetString("Error_PlayHistoryFolderPresetNoPlaylist", resourceCulture);

    public static string Play_history_add_date_range_to_search => ResourceManager.GetString("Play_history_add_date_range_to_search", resourceCulture);

    public static string Msg_confirm_lr2_play_history_schema_install_or_repair => ResourceManager.GetString("Msg_confirm_lr2_play_history_schema_install_or_repair", resourceCulture);

    public static string Msg_success_lr2_play_history_schema_install_or_repair => ResourceManager.GetString("Msg_success_lr2_play_history_schema_install_or_repair", resourceCulture);

    public static string Msg_lr2_play_history_schema_uninstall_not_installed => ResourceManager.GetString("Msg_lr2_play_history_schema_uninstall_not_installed", resourceCulture);

    public static string Msg_success_lr2_play_history_schema_uninstall => ResourceManager.GetString("Msg_success_lr2_play_history_schema_uninstall", resourceCulture);

    public static string Install => ResourceManager.GetString("Install", resourceCulture);

    public static string Install_desc => ResourceManager.GetString("Install_desc", resourceCulture);

    public static string Install_Dst => ResourceManager.GetString("Install_Dst", resourceCulture);

    public static string Install_foldername => ResourceManager.GetString("Install_foldername", resourceCulture);

    public static string Install_new_folder => ResourceManager.GetString("Install_new_folder", resourceCulture);

    public static string Install_new_folder_desc => ResourceManager.GetString("Install_new_folder_desc", resourceCulture);

    public static string Install_to_estimation => ResourceManager.GetString("Install_to_estimation", resourceCulture);

    public static string Json_file_exts => ResourceManager.GetString("Json_file_exts", resourceCulture);

    public static string Korean => ResourceManager.GetString("Korean", resourceCulture);

    public static string Language => ResourceManager.GetString("Language", resourceCulture);

    public static string Level => ResourceManager.GetString("Level", resourceCulture);

    public static string Library => ResourceManager.GetString("Library", resourceCulture);

    public static string Load_Url => ResourceManager.GetString("Load_Url", resourceCulture);

    public static string Maintenance => ResourceManager.GetString("Maintenance", resourceCulture);

    public static string Mark_fixed => ResourceManager.GetString("Mark_fixed", resourceCulture);

    public static string Redetect_encoding => ResourceManager.GetString("Redetect_encoding", resourceCulture);

    public static string Maintenance_encoding_progress_label_format => ResourceManager.GetString("Maintenance_encoding_progress_label_format", resourceCulture);

    public static string Merge_to => ResourceManager.GetString("Merge_to", resourceCulture);

    public static string MissCount => ResourceManager.GetString("MissCount", resourceCulture);

    public static string Monthly => ResourceManager.GetString("Monthly", resourceCulture);

    public static string Move_to => ResourceManager.GetString("Move_to", resourceCulture);

    public static string Move_to_recycle => ResourceManager.GetString("Move_to_recycle", resourceCulture);

    public static string Msg_clear_all_installed => ResourceManager.GetString("Msg_clear_all_installed", resourceCulture);

    public static string Msg_clear_all_pendings => ResourceManager.GetString("Msg_clear_all_pendings", resourceCulture);

    public static string Msg_clear_pendings => ResourceManager.GetString("Msg_clear_pendings", resourceCulture);

    public static string Msg_clear_selected_installed => ResourceManager.GetString("Msg_clear_selected_installed", resourceCulture);

    public static string Msg_clear_selected_pendings => ResourceManager.GetString("Msg_clear_selected_pendings", resourceCulture);

    public static string Msg_conversion_completed => ResourceManager.GetString("Msg_conversion_completed", resourceCulture);

    public static string Msg_conversion_stopped => ResourceManager.GetString("Msg_conversion_stopped", resourceCulture);

    public static string Msg_error_preview => ResourceManager.GetString("Msg_error_preview", resourceCulture);

    public static string Msg_error_timeout_dblock_restore => ResourceManager.GetString("Msg_error_timeout_dblock_restore", resourceCulture);

    public static string Msg_error_timeout_dblock_uninstall => ResourceManager.GetString("Msg_error_timeout_dblock_uninstall", resourceCulture);

    public static string Msg_error_unexpected => ResourceManager.GetString("Msg_error_unexpected", resourceCulture);

    public static string Msg_failed_add_playlist_entry => ResourceManager.GetString("Msg_failed_add_playlist_entry", resourceCulture);

    public static string Msg_failed_backups => ResourceManager.GetString("Msg_failed_backups", resourceCulture);

    public static string Msg_failed_create_playlist_folder => ResourceManager.GetString("Msg_failed_create_playlist_folder", resourceCulture);

    public static string Msg_failed_installation => ResourceManager.GetString("Msg_failed_installation", resourceCulture);

    public static string Msg_failed_load_playlist => ResourceManager.GetString("Msg_failed_load_playlist", resourceCulture);

    public static string Msg_failed_play => ResourceManager.GetString("Msg_failed_play", resourceCulture);

    public static string Msg_failed_playlist_backup => ResourceManager.GetString("Msg_failed_playlist_backup", resourceCulture);

    public static string Msg_failed_playlist_restore => ResourceManager.GetString("Msg_failed_playlist_restore", resourceCulture);

    public static string Msg_failed_remove_playlist_entry => ResourceManager.GetString("Msg_failed_remove_playlist_entry", resourceCulture);

    public static string Msg_failed_remove_playlist_folder => ResourceManager.GetString("Msg_failed_remove_playlist_folder", resourceCulture);

    public static string Msg_failed_save_playlist => ResourceManager.GetString("Msg_failed_save_playlist", resourceCulture);

    public static string Msg_failed_uninstall => ResourceManager.GetString("Msg_failed_uninstall", resourceCulture);

    public static string Msg_fix_installation => ResourceManager.GetString("Msg_fix_installation", resourceCulture);

    public static string Msg_fix_installation_warning => ResourceManager.GetString("Msg_fix_installation_warning", resourceCulture);

    public static string Msg_hide_message => ResourceManager.GetString("Msg_hide_message", resourceCulture);

    public static string Msg_init_column_settings => ResourceManager.GetString("Msg_init_column_settings", resourceCulture);

    public static string Msg_init_completed => ResourceManager.GetString("Msg_init_completed", resourceCulture);

    public static string Msg_init_settings => ResourceManager.GetString("Msg_init_settings", resourceCulture);

    public static string Msg_init_settings_check => ResourceManager.GetString("Msg_init_settings_check", resourceCulture);


    public static string Msg_invalid_setting => ResourceManager.GetString("Msg_invalid_setting", resourceCulture);

    public static string Msg_settings_apply_blocked_during_initialization => ResourceManager.GetString("Msg_settings_apply_blocked_during_initialization", resourceCulture);




    public static string Msg_manual_installation => ResourceManager.GetString("Msg_manual_installation", resourceCulture);

    /// <summary>
    /// 通常インストール時に元パッケージも削除する場合の確認メッセージを取得します。
    /// </summary>
    public static string Msg_manual_installation_delete_source => ResourceManager.GetString("Msg_manual_installation_delete_source", resourceCulture);


    public static string Msg_merge_bms_destination => ResourceManager.GetString("Msg_merge_bms_destination", resourceCulture);

    public static string Msg_open_install_destination_missing => ResourceManager.GetString("Msg_open_install_destination_missing", resourceCulture);

    public static string Msg_open_install_destination_multiple_selected => ResourceManager.GetString("Msg_open_install_destination_multiple_selected", resourceCulture);

    public static string Msg_open_install_destination_not_found => ResourceManager.GetString("Msg_open_install_destination_not_found", resourceCulture);

    public static string Msg_merge_bms_folder => ResourceManager.GetString("Msg_merge_bms_folder", resourceCulture);

    public static string Msg_merge_bms_nested_folders => ResourceManager.GetString("Msg_merge_bms_nested_folders", resourceCulture);

    public static string Msg_merge_bms_nested_folders_unknown => ResourceManager.GetString("Msg_merge_bms_nested_folders_unknown", resourceCulture);

    public static string Msg_merge_bms_target => ResourceManager.GetString("Msg_merge_bms_target", resourceCulture);

    /// <summary>移動先をフォルダーピッカーで選ぶ項目名です。</summary>
    public static string MoveDestinationPick => ResourceManager.GetString("MoveDestinationPick", resourceCulture);

    /// <summary>選んだ親フォルダのパスを示す移動確認です。</summary>
    public static string MoveDestinationConfirm => ResourceManager.GetString("MoveDestinationConfirm", resourceCulture);

    /// <summary>登録ルートの範囲外を選んだときの案内です。</summary>
    public static string MoveDestinationOutside => ResourceManager.GetString("MoveDestinationOutside", resourceCulture);

    /// <summary>所持譜面があるフォルダへの入れ子を防ぐ案内です。</summary>
    public static string MoveDestinationOwned => ResourceManager.GetString("MoveDestinationOwned", resourceCulture);

    /// <summary>移動先がディレクトリリンクを経由するときの案内です。</summary>
    public static string MoveDestinationLink => ResourceManager.GetString("MoveDestinationLink", resourceCulture);

    /// <summary>移動先の存在やアクセスを確認できないときの案内です。</summary>
    public static string MoveDestinationUnavailable => ResourceManager.GetString("MoveDestinationUnavailable", resourceCulture);

    public static string Msg_move_to_recycle => ResourceManager.GetString("Msg_move_to_recycle", resourceCulture);

    public static string Msg_delete_pending_installed_only_packages_permanently => ResourceManager.GetString("Msg_delete_pending_installed_only_packages_permanently", resourceCulture);

    public static string Msg_rename_pending_zero_note_to_invalid_ext => ResourceManager.GetString("Msg_rename_pending_zero_note_to_invalid_ext", resourceCulture);

    public static string Msg_overwrite_pending_installed_only_packages_resources => ResourceManager.GetString("Msg_overwrite_pending_installed_only_packages_resources", resourceCulture);

    public static string Msg_override_level_error_recommended => ResourceManager.GetString("Msg_override_level_error_recommended", resourceCulture);

    public static string Msg_override_level_warning => ResourceManager.GetString("Msg_override_level_warning", resourceCulture);

    public static string Msg_register_chart => ResourceManager.GetString("Msg_register_chart", resourceCulture);

    public static string Msg_remove_chart_info_parse_failure_record => ResourceManager.GetString("Msg_remove_chart_info_parse_failure_record", resourceCulture);

    public static string Msg_remove_folder => ResourceManager.GetString("Msg_remove_folder", resourceCulture);

    public static string Msg_remove_playlist => ResourceManager.GetString("Msg_remove_playlist", resourceCulture);

    public static string Msg_rename_folders => ResourceManager.GetString("Msg_rename_folders", resourceCulture);

    public static string Msg_rename_to_invalid => ResourceManager.GetString("Msg_rename_to_invalid", resourceCulture);

    public static string Msg_score_viewer_no_new_registration => ResourceManager.GetString("Msg_score_viewer_no_new_registration", resourceCulture);

    public static string Msg_show_chart => ResourceManager.GetString("Msg_show_chart", resourceCulture);

    public static string Msg_success_playlist_backup => ResourceManager.GetString("Msg_success_playlist_backup", resourceCulture);

    public static string Msg_success_playlist_restore => ResourceManager.GetString("Msg_success_playlist_restore", resourceCulture);

    public static string Msg_success_register_chart => ResourceManager.GetString("Msg_success_register_chart", resourceCulture);

    public static string Msg_success_uninstall => ResourceManager.GetString("Msg_success_uninstall", resourceCulture);

    public static string Msg_unregister_root_folder => ResourceManager.GetString("Msg_unregister_root_folder", resourceCulture);

    public static string Msg_warn_playlist_backup => ResourceManager.GetString("Msg_warn_playlist_backup", resourceCulture);

    public static string Msg_warn_preview => ResourceManager.GetString("Msg_warn_preview", resourceCulture);

    public static string New => ResourceManager.GetString("New", resourceCulture);

    public static string No_folder_name => ResourceManager.GetString("No_folder_name", resourceCulture);

    public static string None => ResourceManager.GetString("None", resourceCulture);

    public static string Not_found => ResourceManager.GetString("Not_found", resourceCulture);

    public static string Not_use_LR2DB => ResourceManager.GetString("Not_use_LR2DB", resourceCulture);

    public static string Note => ResourceManager.GetString("Note", resourceCulture);

    public static string Now_searching => ResourceManager.GetString("Now_searching", resourceCulture);

    public static string Num_chart => ResourceManager.GetString("Num_chart", resourceCulture);

    public static string Num_folders => ResourceManager.GetString("Num_folders", resourceCulture);

    public static string Num_songs => ResourceManager.GetString("Num_songs", resourceCulture);

    public static string Open_association => ResourceManager.GetString("Open_association", resourceCulture);

    public static string Open_chart_viewer => ResourceManager.GetString("Open_chart_viewer", resourceCulture);

    public static string Open_document => ResourceManager.GetString("Open_document", resourceCulture);

    public static string Open_file_explorer => ResourceManager.GetString("Open_file_explorer", resourceCulture);

    public static string Open_folder_explorer => ResourceManager.GetString("Open_folder_explorer", resourceCulture);

    public static string Open_image => ResourceManager.GetString("Open_image", resourceCulture);

    public static string Open_scoreDB => ResourceManager.GetString("Open_scoreDB", resourceCulture);

    public static string Open_install_destination => ResourceManager.GetString("Open_install_destination", resourceCulture);

    public static string Open_page => ResourceManager.GetString("Open_page", resourceCulture);

    public static string Open_Url => ResourceManager.GetString("Open_Url", resourceCulture);

    public static string Import_Selected_Url => ResourceManager.GetString("Import_Selected_Url", resourceCulture);

    public static string Import_Selected_Url_diff => ResourceManager.GetString("Import_Selected_Url_diff", resourceCulture);

    public static string Open_Url_diff => ResourceManager.GetString("Open_Url_diff", resourceCulture);


    public static string Find_external_package_from_playlist_md5 => ResourceManager.GetString("Find_external_package_from_playlist_md5", resourceCulture);

    public static string Operation_Mode => ResourceManager.GetString("Operation_Mode", resourceCulture);

    public static string Original_URL => ResourceManager.GetString("Original_URL", resourceCulture);

    public static string Override_level => ResourceManager.GetString("Override_level", resourceCulture);

    public static string Pending => ResourceManager.GetString("Pending", resourceCulture);

    public static string Playback => ResourceManager.GetString("Playback", resourceCulture);

    public static string PlayCount => ResourceManager.GetString("PlayCount", resourceCulture);

    public static string Player => ResourceManager.GetString("Player", resourceCulture);

    public static string Player_BMIIDXView_desc => ResourceManager.GetString("Player_BMIIDXView_desc", resourceCulture);

    public static string Player_Internal_desc => ResourceManager.GetString("Player_Internal_desc", resourceCulture);

    /// <summary>再生パネルを拡大したときの表示の見出しです。</summary>
    public static string Playback_expanded_view => ResourceManager.GetString("Playback_expanded_view", resourceCulture);

    /// <summary>拡大時の表示として、プレイヤー面（BMSプレイヤー）を選ぶ項目です。</summary>
    public static string Playback_expanded_view_bms_player => ResourceManager.GetString("Playback_expanded_view_bms_player", resourceCulture);

    /// <summary>拡大時の表示として、画像と曲名だけの音声のみを選ぶ項目です。</summary>
    public static string Playback_expanded_view_sound_only => ResourceManager.GetString("Playback_expanded_view_sound_only", resourceCulture);

    /// <summary>拡大時の表示を選ぶ設定の説明です。</summary>
    public static string Playback_expanded_view_description => ResourceManager.GetString("Playback_expanded_view_description", resourceCulture);

    /// <summary>パネルを自動で開閉する設定の項目名です。</summary>
    public static string Settings_playback_auto_toggle_panel => ResourceManager.GetString("Settings_playback_auto_toggle_panel", resourceCulture);

    /// <summary>パネルを自動で開閉する設定の説明です。</summary>
    public static string Settings_playback_auto_toggle_panel_description => ResourceManager.GetString("Settings_playback_auto_toggle_panel_description", resourceCulture);

    public static string Player_LR2_savewpos => ResourceManager.GetString("Player_LR2_savewpos", resourceCulture);

    public static string Player_LR2_wsize => ResourceManager.GetString("Player_LR2_wsize", resourceCulture);

    public static string Player_Name_Internal => ResourceManager.GetString("Player_Name_Internal", resourceCulture);

    public static string Player_uBMplay_desc => ResourceManager.GetString("Player_uBMplay_desc", resourceCulture);

    public static string Player_PracticeSetA => ResourceManager.GetString("Player_PracticeSetA", resourceCulture);

    public static string Player_PracticeSetB => ResourceManager.GetString("Player_PracticeSetB", resourceCulture);

    public static string Player_PracticeRepeat => ResourceManager.GetString("Player_PracticeRepeat", resourceCulture);

    /// <summary>   マスター に類似したローカライズされた文字列を検索します。</summary>
    public static string Playback_audio_master => ResourceManager.GetString("Playback_audio_master", resourceCulture);

    /// <summary>   キー音 に類似したローカライズされた文字列を検索します。</summary>
    public static string Playback_audio_key => ResourceManager.GetString("Playback_audio_key", resourceCulture);

    /// <summary>   BGM に類似したローカライズされた文字列を検索します。</summary>
    public static string Playback_audio_bgm => ResourceManager.GetString("Playback_audio_bgm", resourceCulture);

    /// <summary>   再生速度 に類似したローカライズされた文字列を検索します。</summary>
    public static string Playback_audio_speed => ResourceManager.GetString("Playback_audio_speed", resourceCulture);

    /// <summary>   音程 に類似したローカライズされた文字列を検索します。</summary>
    public static string Playback_audio_pitch => ResourceManager.GetString("Playback_audio_pitch", resourceCulture);

    /// <summary>   速度と音程を連動 に類似したローカライズされた文字列を検索します。</summary>
    public static string Playback_audio_link_speed_pitch => ResourceManager.GetString("Playback_audio_link_speed_pitch", resourceCulture);

    public static string Player_PracticePreviousMeasure => ResourceManager.GetString("Player_PracticePreviousMeasure", resourceCulture);

    public static string Player_PracticeNextMeasure => ResourceManager.GetString("Player_PracticeNextMeasure", resourceCulture);

    public static string Player_Use => ResourceManager.GetString("Player_Use", resourceCulture);

    public static string Playlist => ResourceManager.GetString("Playlist", resourceCulture);

    public static string Playlist_output => ResourceManager.GetString("Playlist_output", resourceCulture);

    public static string Playlist_output_desc => ResourceManager.GetString("Playlist_output_desc", resourceCulture);

    public static string Playlist_output_root => ResourceManager.GetString("Playlist_output_root", resourceCulture);

    public static string Playlist_output_additional => ResourceManager.GetString("Playlist_output_additional", resourceCulture);

    public static string Playlist_output_additional_name => ResourceManager.GetString("Playlist_output_additional_name", resourceCulture);

    public static string Playlist_output_default_folder_types => ResourceManager.GetString("Playlist_output_default_folder_types", resourceCulture);

    public static string Playlist_output_default_folder_types_desc => ResourceManager.GetString("Playlist_output_default_folder_types_desc", resourceCulture);

    public static string Playlist_output_base => ResourceManager.GetString("Playlist_output_base", resourceCulture);

    public static string Playlist_table_uri => ResourceManager.GetString("Playlist_table_uri", resourceCulture);

    public static string Playlist_md5_url_mapping_tsv_uri => ResourceManager.GetString("Playlist_md5_url_mapping_tsv_uri", resourceCulture);

    public static string Playlist_url_completion_enable => ResourceManager.GetString("Playlist_url_completion_enable", resourceCulture);

    public static string Playlist_url_completion_overwrite => ResourceManager.GetString("Playlist_url_completion_overwrite", resourceCulture);

    public static string Playlist_url_completion_stella_full_enable => ResourceManager.GetString("Playlist_url_completion_stella_full_enable", resourceCulture);

    public static string Error_InvalidPlaylistMd5UrlMappingTsvUri => ResourceManager.GetString("Error_InvalidPlaylistMd5UrlMappingTsvUri", resourceCulture);

    public static string PlaylistProp_asc => ResourceManager.GetString("PlaylistProp_asc", resourceCulture);

    public static string PlaylistProp_datauri => ResourceManager.GetString("PlaylistProp_datauri", resourceCulture);

    public static string PlaylistProp_desc => ResourceManager.GetString("PlaylistProp_desc", resourceCulture);

    public static string PlaylistProp_entrytype => ResourceManager.GetString("PlaylistProp_entrytype", resourceCulture);

    public static string PlaylistProp_folder_order => ResourceManager.GetString("PlaylistProp_folder_order", resourceCulture);

    public static string PlaylistProp_folder_prefix => ResourceManager.GetString("PlaylistProp_folder_prefix", resourceCulture);

    public static string PlaylistProp_folder_type => ResourceManager.GetString("PlaylistProp_folder_type", resourceCulture);

    public static string PlaylistProp_ftype_all => ResourceManager.GetString("PlaylistProp_ftype_all", resourceCulture);

    public static string PlaylistProp_ftype_all_tooltip => ResourceManager.GetString("PlaylistProp_ftype_all_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_all_songs => ResourceManager.GetString("PlaylistProp_ftype_all_songs", resourceCulture);

    public static string PlaylistProp_ftype_all_songs_tooltip => ResourceManager.GetString("PlaylistProp_ftype_all_songs_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_alphabet => ResourceManager.GetString("PlaylistProp_ftype_alphabet", resourceCulture);

    public static string PlaylistProp_ftype_alphabet_tooltip => ResourceManager.GetString("PlaylistProp_ftype_alphabet_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_bp_sort => ResourceManager.GetString("PlaylistProp_ftype_bp_sort", resourceCulture);

    public static string PlaylistProp_ftype_bp_sort_tooltip => ResourceManager.GetString("PlaylistProp_ftype_bp_sort_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_bpm_sort => ResourceManager.GetString("PlaylistProp_ftype_bpm_sort", resourceCulture);

    public static string PlaylistProp_ftype_bpm_sort_tooltip => ResourceManager.GetString("PlaylistProp_ftype_bpm_sort_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_clear => ResourceManager.GetString("PlaylistProp_ftype_clear", resourceCulture);

    public static string PlaylistProp_ftype_clear_tooltip => ResourceManager.GetString("PlaylistProp_ftype_clear_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_desc => ResourceManager.GetString("PlaylistProp_ftype_desc", resourceCulture);

    public static string PlaylistProp_ftype_djlevel => ResourceManager.GetString("PlaylistProp_ftype_djlevel", resourceCulture);

    public static string PlaylistProp_ftype_djlevel_tooltip => ResourceManager.GetString("PlaylistProp_ftype_djlevel_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_etc => ResourceManager.GetString("PlaylistProp_ftype_etc", resourceCulture);

    public static string PlaylistProp_ftype_etc_tooltip => ResourceManager.GetString("PlaylistProp_ftype_etc_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_level => ResourceManager.GetString("PlaylistProp_ftype_level", resourceCulture);

    public static string PlaylistProp_ftype_level_tooltip => ResourceManager.GetString("PlaylistProp_ftype_level_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_play_count_sort => ResourceManager.GetString("PlaylistProp_ftype_play_count_sort", resourceCulture);

    public static string PlaylistProp_ftype_play_count_sort_tooltip => ResourceManager.GetString("PlaylistProp_ftype_play_count_sort_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_last_play_sort => ResourceManager.GetString("PlaylistProp_ftype_last_play_sort", resourceCulture);

    public static string PlaylistProp_ftype_last_play_sort_tooltip => ResourceManager.GetString("PlaylistProp_ftype_last_play_sort_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_random => ResourceManager.GetString("PlaylistProp_ftype_random", resourceCulture);

    public static string PlaylistProp_ftype_random_tooltip => ResourceManager.GetString("PlaylistProp_ftype_random_tooltip", resourceCulture);

    public static string PlaylistProp_ftype_user => ResourceManager.GetString("PlaylistProp_ftype_user", resourceCulture);

    public static string PlaylistProp_ftype_user_tooltip => ResourceManager.GetString("PlaylistProp_ftype_user_tooltip", resourceCulture);

    public static string PlaylistProp_headeruri => ResourceManager.GetString("PlaylistProp_headeruri", resourceCulture);

    public static string PlaylistProp_make_root => ResourceManager.GetString("PlaylistProp_make_root", resourceCulture);

    public static string PlaylistProp_output_dst => ResourceManager.GetString("PlaylistProp_output_dst", resourceCulture);

    public static string PlaylistProp_pageuri => ResourceManager.GetString("PlaylistProp_pageuri", resourceCulture);

    public static string PlaylistProp_playlist_name => ResourceManager.GetString("PlaylistProp_playlist_name", resourceCulture);

    public static string PlaylistProp_save_name => ResourceManager.GetString("PlaylistProp_save_name", resourceCulture);

    public static string PlaylistProp_sortkey => ResourceManager.GetString("PlaylistProp_sortkey", resourceCulture);

    public static string PlaylistProp_sortorder_song => ResourceManager.GetString("PlaylistProp_sortorder_song", resourceCulture);

    public static string PlaylistProp_symbol => ResourceManager.GetString("PlaylistProp_symbol", resourceCulture);

    public static string PlaylistProp_syncmode => ResourceManager.GetString("PlaylistProp_syncmode", resourceCulture);

    public static string Property => ResourceManager.GetString("Property", resourceCulture);



    public static string Record => ResourceManager.GetString("Record", resourceCulture);

    public static string Recording => ResourceManager.GetString("Recording", resourceCulture);

    public static string Record_setting => ResourceManager.GetString("Record_setting", resourceCulture);

    public static string Record_setting_encoder => ResourceManager.GetString("Record_setting_encoder", resourceCulture);

    public static string Record_setting_encoder_desc => ResourceManager.GetString("Record_setting_encoder_desc", resourceCulture);

    public static string Record_setting_encoder_dir => ResourceManager.GetString("Record_setting_encoder_dir", resourceCulture);

    public static string Record_setting_encoder_dir_dialog => ResourceManager.GetString("Record_setting_encoder_dir_dialog", resourceCulture);

    public static string Record_setting_encoder_tooltip => ResourceManager.GetString("Record_setting_encoder_tooltip", resourceCulture);

    public static string Record_setting_filename => ResourceManager.GetString("Record_setting_filename", resourceCulture);

    public static string Record_setting_filetype => ResourceManager.GetString("Record_setting_filetype", resourceCulture);

    public static string Record_setting_format => ResourceManager.GetString("Record_setting_format", resourceCulture);

    public static string Record_setting_gain => ResourceManager.GetString("Record_setting_gain", resourceCulture);

    public static string Record_setting_normalize => ResourceManager.GetString("Record_setting_normalize", resourceCulture);

    public static string Record_setting_normalize_average => ResourceManager.GetString("Record_setting_normalize_average", resourceCulture);

    public static string Record_setting_normalize_none => ResourceManager.GetString("Record_setting_normalize_none", resourceCulture);

    public static string Record_setting_normalize_peak => ResourceManager.GetString("Record_setting_normalize_peak", resourceCulture);

    public static string Record_setting_quality => ResourceManager.GetString("Record_setting_quality", resourceCulture);

    public static string Record_setting_replacepattern => ResourceManager.GetString("Record_setting_replacepattern", resourceCulture);

    public static string Record_setting_samplerate => ResourceManager.GetString("Record_setting_samplerate", resourceCulture);

    public static string Register_chart_with_viewer => ResourceManager.GetString("Register_chart_with_viewer", resourceCulture);

    public static string Reinstall_to_estimation => ResourceManager.GetString("Reinstall_to_estimation", resourceCulture);

    public static string Recheck_zero_note => ResourceManager.GetString("Recheck_zero_note", resourceCulture);

    public static string Reload => ResourceManager.GetString("Reload", resourceCulture);

    public static string Reinitialize_library => ResourceManager.GetString("Reinitialize_library", resourceCulture);

    public static string Remarks_URL => ResourceManager.GetString("Remarks_URL", resourceCulture);

    public static string Remove => ResourceManager.GetString("Remove", resourceCulture);

    public static string Remove_playlist_entry => ResourceManager.GetString("Remove_playlist_entry", resourceCulture);

    public static string Remove_chart_file => ResourceManager.GetString("Remove_chart_file", resourceCulture);

    public static string Remove_chart_info_parse_failure_record => ResourceManager.GetString("Remove_chart_info_parse_failure_record", resourceCulture);

    public static string Remove_folder => ResourceManager.GetString("Remove_folder", resourceCulture);

    public static string Remove_ignore => ResourceManager.GetString("Remove_ignore", resourceCulture);

    public static string Remove_playlist => ResourceManager.GetString("Remove_playlist", resourceCulture);

    public static string Rename_folder => ResourceManager.GetString("Rename_folder", resourceCulture);

    public static string Rename_folder_auto => ResourceManager.GetString("Rename_folder_auto", resourceCulture);

    public static string Rename_invalid_ext => ResourceManager.GetString("Rename_invalid_ext", resourceCulture);

    public static string Rename_pending_zero_note_to_invalid_ext => ResourceManager.GetString("Rename_pending_zero_note_to_invalid_ext", resourceCulture);

    public static string Rescan => ResourceManager.GetString("Rescan", resourceCulture);

    public static string Rescan_all_charts => ResourceManager.GetString("Rescan_all_charts", resourceCulture);

    public static string Msg_rescan_all_charts_confirm => ResourceManager.GetString("Msg_rescan_all_charts_confirm", resourceCulture);

    public static string Maintenance_rescan_progress_label_format => ResourceManager.GetString("Maintenance_rescan_progress_label_format", resourceCulture);

    public static string Maintenance_rescan_complete => ResourceManager.GetString("Maintenance_rescan_complete", resourceCulture);

    public static string Maintenance_rescan_canceled => ResourceManager.GetString("Maintenance_rescan_canceled", resourceCulture);

    public static string Sampling_format => ResourceManager.GetString("Sampling_format", resourceCulture);

    public static string Sampling_rate => ResourceManager.GetString("Sampling_rate", resourceCulture);

    public static string Save_data_file => ResourceManager.GetString("Save_data_file", resourceCulture);


    public static string Save_header_file => ResourceManager.GetString("Save_header_file", resourceCulture);

    public static string Save_to => ResourceManager.GetString("Save_to", resourceCulture);

    public static string Schedule => ResourceManager.GetString("Schedule", resourceCulture);

    public static string Score => ResourceManager.GetString("Score", resourceCulture);

    public static string ScoreDB => ResourceManager.GetString("ScoreDB", resourceCulture);

    public static string Search_duplicates => ResourceManager.GetString("Search_duplicates", resourceCulture);

    public static string Search_garbled => ResourceManager.GetString("Search_garbled", resourceCulture);

    public static string Keyword_search_help_button_tooltip => ResourceManager.GetString("Keyword_search_help_button_tooltip", resourceCulture);

    public static string Keyword_search_help_template => ResourceManager.GetString("Keyword_search_help_template", resourceCulture);

    public static string Keyword_search_help_fields_bmsfile => ResourceManager.GetString("Keyword_search_help_fields_bmsfile", resourceCulture);

    public static string Keyword_search_help_fields_playlist_detail => ResourceManager.GetString("Keyword_search_help_fields_playlist_detail", resourceCulture);

    public static string Keyword_search_help_fields_playlist_summary => ResourceManager.GetString("Keyword_search_help_fields_playlist_summary", resourceCulture);

    public static string Keyword_search_help_fields_play_history => ResourceManager.GetString("Keyword_search_help_fields_play_history", resourceCulture);

    public static string Keyword_search_completion_fields_header => ResourceManager.GetString("Keyword_search_completion_fields_header", resourceCulture);

    public static string Keyword_search_completion_history_header => ResourceManager.GetString("Keyword_search_completion_history_header", resourceCulture);

    public static string Keyword_search_completion_favorites_header => ResourceManager.GetString("Keyword_search_completion_favorites_header", resourceCulture);

    public static string Keyword_search_completion_values_header => ResourceManager.GetString("Keyword_search_completion_values_header", resourceCulture);

    public static string Keyword_search_remove_favorite_tooltip => ResourceManager.GetString("Keyword_search_remove_favorite_tooltip", resourceCulture);

    public static string Keyword_search_add_favorite_tooltip => ResourceManager.GetString("Keyword_search_add_favorite_tooltip", resourceCulture);

    public static string Keyword_search_delete_history_tooltip => ResourceManager.GetString("Keyword_search_delete_history_tooltip", resourceCulture);

    public static string Keyword_search_editor_name => ResourceManager.GetString("Keyword_search_editor_name", resourceCulture);

    public static string Keyword_search_summary_editor_name => ResourceManager.GetString("Keyword_search_summary_editor_name", resourceCulture);

    public static string Keyword_search_warning_unknown_field => ResourceManager.GetString("Keyword_search_warning_unknown_field", resourceCulture);

    public static string Keyword_search_warning_empty_field_term => ResourceManager.GetString("Keyword_search_warning_empty_field_term", resourceCulture);

    public static string Keyword_search_warning_empty_negation => ResourceManager.GetString("Keyword_search_warning_empty_negation", resourceCulture);

    public static string Keyword_search_warning_empty_or => ResourceManager.GetString("Keyword_search_warning_empty_or", resourceCulture);

    public static string Keyword_search_warning_invalid_regex => ResourceManager.GetString("Keyword_search_warning_invalid_regex", resourceCulture);

    public static string Keyword_search_warning_invalid_date => ResourceManager.GetString("Keyword_search_warning_invalid_date", resourceCulture);

    public static string Search_zero_note => ResourceManager.GetString("Search_zero_note", resourceCulture);

    public static string Searching => ResourceManager.GetString("Searching", resourceCulture);

    public static string Shared => ResourceManager.GetString("Shared", resourceCulture);

    public static string Size => ResourceManager.GetString("Size", resourceCulture);

    public static string Skip => ResourceManager.GetString("Skip", resourceCulture);

    public static string Success => ResourceManager.GetString("Success", resourceCulture);

    public static string Target => ResourceManager.GetString("Target", resourceCulture);

    public static string Title => ResourceManager.GetString("Title", resourceCulture);

    public static string Tooltip_fast_forward => ResourceManager.GetString("Tooltip_fast_forward", resourceCulture);

    public static string Tooltip_loading => ResourceManager.GetString("Tooltip_loading", resourceCulture);

    public static string Tooltip_pause => ResourceManager.GetString("Tooltip_pause", resourceCulture);

    public static string Tooltip_play => ResourceManager.GetString("Tooltip_play", resourceCulture);

    public static string Tooltip_rewind => ResourceManager.GetString("Tooltip_rewind", resourceCulture);

    public static string Tooltip_searching => ResourceManager.GetString("Tooltip_searching", resourceCulture);

    public static string Unregistered => ResourceManager.GetString("Unregistered", resourceCulture);

    public static string Unregistered_in_lr2_db => ResourceManager.GetString("Unregistered_in_lr2_db", resourceCulture);

    public static string Update_history => ResourceManager.GetString("Update_history", resourceCulture);

    public static string Update_history_v0340_1 => ResourceManager.GetString("Update_history_v0340_1", resourceCulture);

    public static string Update_history_v0340_2 => ResourceManager.GetString("Update_history_v0340_2", resourceCulture);

    public static string Update_history_v0350_1 => ResourceManager.GetString("Update_history_v0350_1", resourceCulture);

    public static string Update_history_v0350_2 => ResourceManager.GetString("Update_history_v0350_2", resourceCulture);

    public static string Update_history_v0350_3 => ResourceManager.GetString("Update_history_v0350_3", resourceCulture);

    public static string Update_history_v0353_1 => ResourceManager.GetString("Update_history_v0353_1", resourceCulture);
    public static string Update_history_v1000_1 => ResourceManager.GetString("Update_history_v1000_1", resourceCulture);

    public static string Use_LR2_DB => ResourceManager.GetString("Use_LR2_DB", resourceCulture);

    /// <summary>プレイヤー連携の見出しに使うLR2の名称です。</summary>
    public static string PlayerNameLr2 => ResourceManager.GetString("PlayerNameLr2", resourceCulture);

    public static string Player_integration => ResourceManager.GetString("Player_integration", resourceCulture);
    public static string Score_and_play_history_source => ResourceManager.GetString("Score_and_play_history_source", resourceCulture);

    /// <summary>BMZ Playerの表示名です。</summary>
    public static string PlayerNameBmz => ResourceManager.GetString("PlayerNameBmz", resourceCulture);

    /// <summary>BMZ Playerのデータフォルダ欄のラベルです。</summary>
    public static string Settings_bmz_data_directory => ResourceManager.GetString("Settings_bmz_data_directory", resourceCulture);

    /// <summary>BMZ Playerのプロファイル欄のラベルです。</summary>
    public static string Settings_bmz_profile => ResourceManager.GetString("Settings_bmz_profile", resourceCulture);

    /// <summary>BMZ Playerのデータフォルダが成立しないときに表示する理由です。</summary>
    public static string Error_InvalidBmzDataDirectory => ResourceManager.GetString("Error_InvalidBmzDataDirectory", resourceCulture);

    /// <summary>BMZ Playerのプロファイル設定が成立しないときに表示する理由です。</summary>
    public static string Error_InvalidBmzProfile => ResourceManager.GetString("Error_InvalidBmzProfile", resourceCulture);
    public static string Settings_lr2_score_source_requires_linked_mode => ResourceManager.GetString("Settings_lr2_score_source_requires_linked_mode", resourceCulture);

    public static string Use_beatoraja_bmt_output => ResourceManager.GetString("Use_beatoraja_bmt_output", resourceCulture);

    public static string About_this_app => ResourceManager.GetString("About_this_app", resourceCulture);

    public static string Version_info => ResourceManager.GetString("Version_info", resourceCulture);

    public static string Warning => ResourceManager.GetString("Warning", resourceCulture);

    public static string Warning_LR2RootPathNotSet => ResourceManager.GetString("Warning_LR2RootPathNotSet", resourceCulture);

    public static string Warning_LR2RootPathInferredFormat => ResourceManager.GetString("Warning_LR2RootPathInferredFormat", resourceCulture);

    public static string Weekly => ResourceManager.GetString("Weekly", resourceCulture);

    public static string Playlist_summary_header => ResourceManager.GetString("Playlist_summary_header", resourceCulture);

    public static string Playlist_summary_format => ResourceManager.GetString("Playlist_summary_format", resourceCulture);

    public static string Playlist_summary_status_header => ResourceManager.GetString("Playlist_summary_status_header", resourceCulture);

    public static string Playlist_summary_apply_current_order_to_bmt_sort => ResourceManager.GetString("Playlist_summary_apply_current_order_to_bmt_sort", resourceCulture);

    public static string Playlist_summary_move_to_bmt_sort_top => ResourceManager.GetString("Playlist_summary_move_to_bmt_sort_top", resourceCulture);

    public static string Playlist_summary_move_to_bmt_sort_bottom => ResourceManager.GetString("Playlist_summary_move_to_bmt_sort_bottom", resourceCulture);

    public static string Playlist_summary_bulk_edit => ResourceManager.GetString("Playlist_summary_bulk_edit", resourceCulture);

    public static string Playlist_summary_bulk_target_count => ResourceManager.GetString("Playlist_summary_bulk_target_count", resourceCulture);

    public static string Playlist_summary_bulk_custom_folder_output => ResourceManager.GetString("Playlist_summary_bulk_custom_folder_output", resourceCulture);

    public static string Playlist_summary_bulk_root_folder => ResourceManager.GetString("Playlist_summary_bulk_root_folder", resourceCulture);

    public static string Playlist_summary_bulk_external_sync => ResourceManager.GetString("Playlist_summary_bulk_external_sync", resourceCulture);

    public static string Playlist_summary_bulk_bmt_output => ResourceManager.GetString("Playlist_summary_bulk_bmt_output", resourceCulture);

    public static string Playlist_summary_bulk_output_base => ResourceManager.GetString("Playlist_summary_bulk_output_base", resourceCulture);

    public static string Playlist_summary_bulk_external_property_initialization => ResourceManager.GetString("Playlist_summary_bulk_external_property_initialization", resourceCulture);

    public static string Playlist_summary_bulk_apply_custom_folder_output => ResourceManager.GetString("Playlist_summary_bulk_apply_custom_folder_output", resourceCulture);

    public static string Playlist_summary_bulk_apply_root_folder => ResourceManager.GetString("Playlist_summary_bulk_apply_root_folder", resourceCulture);

    public static string Playlist_summary_bulk_apply_external_sync => ResourceManager.GetString("Playlist_summary_bulk_apply_external_sync", resourceCulture);

    public static string Playlist_summary_bulk_apply_bmt_output => ResourceManager.GetString("Playlist_summary_bulk_apply_bmt_output", resourceCulture);

    public static string Playlist_summary_bulk_apply_output_base => ResourceManager.GetString("Playlist_summary_bulk_apply_output_base", resourceCulture);

    public static string Playlist_summary_bulk_apply_external_property_initialization => ResourceManager.GetString("Playlist_summary_bulk_apply_external_property_initialization", resourceCulture);

    public static string Playlist_summary_bulk_initialize_playlist_name => ResourceManager.GetString("Playlist_summary_bulk_initialize_playlist_name", resourceCulture);

    public static string Playlist_summary_bulk_initialize_symbol => ResourceManager.GetString("Playlist_summary_bulk_initialize_symbol", resourceCulture);

    public static string Playlist_summary_bulk_initialize_compat_prefix => ResourceManager.GetString("Playlist_summary_bulk_initialize_compat_prefix", resourceCulture);

    public static string Playlist_summary_bulk_initialize_output_dir => ResourceManager.GetString("Playlist_summary_bulk_initialize_output_dir", resourceCulture);

    public static string Playlist_summary_bulk_no_change => ResourceManager.GetString("Playlist_summary_bulk_no_change", resourceCulture);

    public static string Playlist_summary_bulk_on => ResourceManager.GetString("Playlist_summary_bulk_on", resourceCulture);

    public static string Playlist_summary_bulk_off => ResourceManager.GetString("Playlist_summary_bulk_off", resourceCulture);

    public static string Playlist_sync_status_none => ResourceManager.GetString("Playlist_sync_status_none", resourceCulture);

    public static string Playlist_sync_status_ok => ResourceManager.GetString("Playlist_sync_status_ok", resourceCulture);

    public static string Playlist_sync_status_updated => ResourceManager.GetString("Playlist_sync_status_updated", resourceCulture);

    public static string Playlist_sync_status_header => ResourceManager.GetString("Playlist_sync_status_header", resourceCulture);

    public static string Playlist_sync_status_header_url => ResourceManager.GetString("Playlist_sync_status_header_url", resourceCulture);

    public static string Playlist_sync_status_data => ResourceManager.GetString("Playlist_sync_status_data", resourceCulture);

    public static string Playlist_sync_status_invalid_url => ResourceManager.GetString("Playlist_sync_status_invalid_url", resourceCulture);

    public static string Playlist_sync_status_404 => ResourceManager.GetString("Playlist_sync_status_404", resourceCulture);

    public static string Playlist_sync_status_403 => ResourceManager.GetString("Playlist_sync_status_403", resourceCulture);

    public static string Playlist_sync_status_http => ResourceManager.GetString("Playlist_sync_status_http", resourceCulture);

    public static string Playlist_sync_status_network => ResourceManager.GetString("Playlist_sync_status_network", resourceCulture);

    public static string Playlist_sync_status_unknown => ResourceManager.GetString("Playlist_sync_status_unknown", resourceCulture);

    public static string MessageBoxTitle_Error => ResourceManager.GetString("MessageBoxTitle_Error", resourceCulture);


    public static string MessageBoxTitle_Warning => ResourceManager.GetString("MessageBoxTitle_Warning", resourceCulture);


    public static string MessageBoxTitle_Confirm => ResourceManager.GetString("MessageBoxTitle_Confirm", resourceCulture);




    public static string Warning_AlreadyInstalled => ResourceManager.GetString("Warning_AlreadyInstalled", resourceCulture);


    public static string Warning_SingleBmsFile => ResourceManager.GetString("Warning_SingleBmsFile", resourceCulture);


    public static string Warning_SingleBmsonFile => ResourceManager.GetString("Warning_SingleBmsonFile", resourceCulture);


    /// <summary>資源を持つ親子譜面フォルダの導入禁止を案内します。</summary>
    public static string Warning_ResourceBearingNestedCharts => ResourceManager.GetString("Warning_ResourceBearingNestedCharts", resourceCulture);

    /// <summary>資源を持つ入れ子の重要警告要約です。</summary>
    public static string WarningDigest_ResourceBearingNestedCharts => ResourceManager.GetString("WarningDigest_ResourceBearingNestedCharts", resourceCulture);

    public static string Warning_NestedChartFileInPackage => ResourceManager.GetString("Warning_NestedChartFileInPackage", resourceCulture);


    public static string WarningDigest_NestedChart => ResourceManager.GetString("WarningDigest_NestedChart", resourceCulture);


    public static string WarningDigest_ZeroNoteMismatch => ResourceManager.GetString("WarningDigest_ZeroNoteMismatch", resourceCulture);


    public static string WarningDigest_ChartInfoParseFailure => ResourceManager.GetString("WarningDigest_ChartInfoParseFailure", resourceCulture);


    public static string WarningDigest_Lr2PathEncodingUnsupported => ResourceManager.GetString("WarningDigest_Lr2PathEncodingUnsupported", resourceCulture);


    public static string WarningDigest_Lr2PathTooLong => ResourceManager.GetString("WarningDigest_Lr2PathTooLong", resourceCulture);


    public static string WarningDigest_Lr2ResourcePathUnsupported => ResourceManager.GetString("WarningDigest_Lr2ResourcePathUnsupported", resourceCulture);


    public static string WarningDigest_Lr2ResourcePathTooLong => ResourceManager.GetString("WarningDigest_Lr2ResourcePathTooLong", resourceCulture);


    public static string WarningDigest_DuplicateChart => ResourceManager.GetString("WarningDigest_DuplicateChart", resourceCulture);


    public static string WarningDigest_InstallEstimationAmbiguous => ResourceManager.GetString("WarningDigest_InstallEstimationAmbiguous", resourceCulture);


    public static string WarningDigest_InstallEstimationMetadataMismatch => ResourceManager.GetString("WarningDigest_InstallEstimationMetadataMismatch", resourceCulture);


    public static string WarningDigest_InstallEstimationReinstallNotImproved => ResourceManager.GetString("WarningDigest_InstallEstimationReinstallNotImproved", resourceCulture);


    public static string WarningDigest_InstalledDestinationAmbiguous => ResourceManager.GetString("WarningDigest_InstalledDestinationAmbiguous", resourceCulture);


    public static string WarningDigest_InstalledDestinationAutoAppliedAmbiguous => ResourceManager.GetString("WarningDigest_InstalledDestinationAutoAppliedAmbiguous", resourceCulture);


    public static string WarningDigest_UnsupportedResourcePath => ResourceManager.GetString("WarningDigest_UnsupportedResourcePath", resourceCulture);


    public static string WarningDigest_InstalledDestinationResolveFailed => ResourceManager.GetString("WarningDigest_InstalledDestinationResolveFailed", resourceCulture);


    public static string WarningDigest_SourceSurfaceScanLimitExceeded => ResourceManager.GetString("WarningDigest_SourceSurfaceScanLimitExceeded", resourceCulture);


    public static string WarningDigest_InstallEstimationLowConfidence => ResourceManager.GetString("WarningDigest_InstallEstimationLowConfidence", resourceCulture);


    public static string WarningDigest_AlreadyInstalled => ResourceManager.GetString("WarningDigest_AlreadyInstalled", resourceCulture);


    public static string WarningDigest_SingleBmsFile => ResourceManager.GetString("WarningDigest_SingleBmsFile", resourceCulture);


    public static string WarningDigest_SingleBmsonFile => ResourceManager.GetString("WarningDigest_SingleBmsonFile", resourceCulture);


    public static string WarningDigest_ResourceMissing => ResourceManager.GetString("WarningDigest_ResourceMissing", resourceCulture);


    public static string WarningDigest_ImageMissing => ResourceManager.GetString("WarningDigest_ImageMissing", resourceCulture);


    public static string WarningDigest_Other => ResourceManager.GetString("WarningDigest_Other", resourceCulture);


    public static string Warning_InstallEstimationAmbiguousPrefix => ResourceManager.GetString("Warning_InstallEstimationAmbiguousPrefix", resourceCulture);


    public static string Warning_InstallEstimationAmbiguous => ResourceManager.GetString("Warning_InstallEstimationAmbiguous", resourceCulture);


    /// <summary>TITLE / ARTISTの不一致または比較材料不足で自動確定しない旨を示します。</summary>
    public static string Warning_InstallEstimationMetadataMismatchPrefix => ResourceManager.GetString("Warning_InstallEstimationMetadataMismatchPrefix", resourceCulture);


    /// <summary>基本情報の一致を十分に確認できない理由と、先頭候補パスの書式を返します。</summary>
    public static string Warning_InstallEstimationMetadataMismatch => ResourceManager.GetString("Warning_InstallEstimationMetadataMismatch", resourceCulture);


    public static string Warning_InstallEstimationReinstallNotImprovedPrefix => ResourceManager.GetString("Warning_InstallEstimationReinstallNotImprovedPrefix", resourceCulture);


    public static string Warning_InstallEstimationReinstallNotImproved => ResourceManager.GetString("Warning_InstallEstimationReinstallNotImproved", resourceCulture);


    public static string Warning_InstalledDestinationAmbiguous => ResourceManager.GetString("Warning_InstalledDestinationAmbiguous", resourceCulture);


    public static string Warning_InstalledDestinationAutoAppliedAmbiguous => ResourceManager.GetString("Warning_InstalledDestinationAutoAppliedAmbiguous", resourceCulture);


    public static string Warning_InstalledDestinationResolveFailed => ResourceManager.GetString("Warning_InstalledDestinationResolveFailed", resourceCulture);


    public static string Warning_UnsupportedResourcePath => ResourceManager.GetString("Warning_UnsupportedResourcePath", resourceCulture);


    public static string Warning_SourceSurfaceScanLimitExceeded => ResourceManager.GetString("Warning_SourceSurfaceScanLimitExceeded", resourceCulture);


    public static string AppSchemaRepairWarningMessage => ResourceManager.GetString("AppSchemaRepairWarningMessage", resourceCulture);


    public static string AppSchemaRepairWarningTitle => ResourceManager.GetString("AppSchemaRepairWarningTitle", resourceCulture);


    public static string Warning_DuplicateBmsFile => ResourceManager.GetString("Warning_DuplicateBmsFile", resourceCulture);


    public static string Warning_ZeroNoteMismatch => ResourceManager.GetString("Warning_ZeroNoteMismatch", resourceCulture);


    public static string Warning_ChartInfoParseFailure => ResourceManager.GetString("Warning_ChartInfoParseFailure", resourceCulture);


    public static string Warning_Lr2PathEncodingUnsupported => ResourceManager.GetString("Warning_Lr2PathEncodingUnsupported", resourceCulture);


    public static string Warning_Lr2PathTooLong => ResourceManager.GetString("Warning_Lr2PathTooLong", resourceCulture);


    public static string Warning_Lr2ResourcePathUnsupported => ResourceManager.GetString("Warning_Lr2ResourcePathUnsupported", resourceCulture);


    public static string Warning_Lr2ResourcePathTooLong => ResourceManager.GetString("Warning_Lr2ResourcePathTooLong", resourceCulture);


    public static string Chart_info_parse_errors => ResourceManager.GetString("Chart_info_parse_errors", resourceCulture);


    public static string Header_InstallDstTitle => ResourceManager.GetString("Header_InstallDstTitle", resourceCulture);


    public static string Header_InstallDstArtist => ResourceManager.GetString("Header_InstallDstArtist", resourceCulture);

    /// <summary>BPを解析ノーツ数に対する割合で表示する列の見出しです。</summary>
    public static string Header_BpPercent => ResourceManager.GetString("Header_BpPercent", resourceCulture);


    public static string Error_FileNotFound => ResourceManager.GetString("Error_FileNotFound", resourceCulture);


    public static string Error_DirectoryNotFound => ResourceManager.GetString("Error_DirectoryNotFound", resourceCulture);


    public static string NewFolderName => ResourceManager.GetString("NewFolderName", resourceCulture);


    public static string Error_LR2SongDBNotFound => ResourceManager.GetString("Error_LR2SongDBNotFound", resourceCulture);


    public static string Error_LR2ScoreDBNotFound => ResourceManager.GetString("Error_LR2ScoreDBNotFound", resourceCulture);



    public static string Error_PathTooLong => ResourceManager.GetString("Error_PathTooLong", resourceCulture);

    public static string Error_InvalidBeatorajaScoreDbPath => ResourceManager.GetString("Error_InvalidBeatorajaScoreDbPath", resourceCulture);

    public static string Error_InvalidBeatorajaBmtTablePath => ResourceManager.GetString("Error_InvalidBeatorajaBmtTablePath", resourceCulture);

    public static string Error_InvalidBeatorajaRootPath => ResourceManager.GetString("Error_InvalidBeatorajaRootPath", resourceCulture);


    public static string Warn_LR2LeapYearFolderDetected => ResourceManager.GetString("Warn_LR2LeapYearFolderDetected", resourceCulture);


    public static string Error_FailedToChangeDate => ResourceManager.GetString("Error_FailedToChangeDate", resourceCulture);


    public static string Warn_LR2LeapYearBugDetected => ResourceManager.GetString("Warn_LR2LeapYearBugDetected", resourceCulture);


    public static string Error_InitializationFailed => ResourceManager.GetString("Error_InitializationFailed", resourceCulture);


    public static string Error_BmsLoadFailedSkip => ResourceManager.GetString("Error_BmsLoadFailedSkip", resourceCulture);


    /// <summary>同じ見出し・重要度の通知を一つにまとめるときの件数の行です。{0}は件数です。</summary>
    public static string Notice_GroupedCount => ResourceManager.GetString("Notice_GroupedCount", resourceCulture);


    /// <summary>サブフォルダ譜面の整理に関する2設定をまとめる小見出しです。</summary>
    public static string Details_nested_charts_header => ResourceManager.GetString("Details_nested_charts_header", resourceCulture);

    /// <summary>サブフォルダ譜面の定義、2設定の対象条件、元ファイルの変更と、整理しない場合に保留で止まりうることを説明します。</summary>
    public static string Details_nested_charts_header_description => ResourceManager.GetString("Details_nested_charts_header_description", resourceCulture);

    /// <summary>取り込み時に0ノーツ譜面を無効化する設定の表示名です。</summary>
    public static string Details_disable_zero_note_nested_charts => ResourceManager.GetString("Details_disable_zero_note_nested_charts", resourceCulture);

    /// <summary>無効化の判定、BMSONを対象外とすることと、移動より優先することを説明します。</summary>
    public static string Details_disable_zero_note_nested_charts_description => ResourceManager.GetString("Details_disable_zero_note_nested_charts_description", resourceCulture);

    /// <summary>取り込み時に音源充足率が改善する譜面を移動する設定の表示名です。</summary>
    public static string Details_move_nested_charts_with_missing_audio => ResourceManager.GetString("Details_move_nested_charts_with_missing_audio", resourceCulture);

    /// <summary>移動の条件、BMSONも対象とすることと、移動しない譜面を説明します。</summary>
    public static string Details_move_nested_charts_with_missing_audio_description => ResourceManager.GetString("Details_move_nested_charts_with_missing_audio_description", resourceCulture);

    /// <summary>全使用リソースを必須にする詳細設定の表示名です。</summary>
    public static string Details_require_complete_used_resources_for_auto_install => ResourceManager.GetString("Details_require_complete_used_resources_for_auto_install", resourceCulture);

    /// <summary>設定ON/OFFの自動新規導入条件と、不足を確認した後の手動導入を説明します。</summary>
    public static string Details_require_complete_used_resources_for_auto_install_description => ResourceManager.GetString("Details_require_complete_used_resources_for_auto_install_description", resourceCulture);

    public static string Warning_WavFilesNotFound => ResourceManager.GetString("Warning_WavFilesNotFound", resourceCulture);


    public static string Warning_BgaFilesNotFound => ResourceManager.GetString("Warning_BgaFilesNotFound", resourceCulture);


    public static string Warning_MovieFilesNotFound => ResourceManager.GetString("Warning_MovieFilesNotFound", resourceCulture);


    public static string Warning_StagefileNotFound => ResourceManager.GetString("Warning_StagefileNotFound", resourceCulture);


    public static string Warning_BackbmpNotFound => ResourceManager.GetString("Warning_BackbmpNotFound", resourceCulture);


    public static string Warning_BannerNotFound => ResourceManager.GetString("Warning_BannerNotFound", resourceCulture);


    public static string Warn_InstallAbortedFilesNotFound => ResourceManager.GetString("Warn_InstallAbortedFilesNotFound", resourceCulture);


    public static string Error_InstallFailed => ResourceManager.GetString("Error_InstallFailed", resourceCulture);


    public static string Error_FolderDeleteFailed => ResourceManager.GetString("Error_FolderDeleteFailed", resourceCulture);


    public static string Confirm_NormalInstallOverride => ResourceManager.GetString("Confirm_NormalInstallOverride", resourceCulture);


    public static string Confirm_NormalInstallTitle => ResourceManager.GetString("Confirm_NormalInstallTitle", resourceCulture);


    public static string Playlist_collect_unowned => ResourceManager.GetString("Playlist_collect_unowned", resourceCulture);


    public static string Playlist_import_unowned_diffs => ResourceManager.GetString("Playlist_import_unowned_diffs", resourceCulture);


    public static string Playlist_acquisition_scope_selected_rows => ResourceManager.GetString("Playlist_acquisition_scope_selected_rows", resourceCulture);


    public static string Playlist_acquisition_scope_table => ResourceManager.GetString("Playlist_acquisition_scope_table", resourceCulture);


    public static string Playlist_acquisition_scope_tables => ResourceManager.GetString("Playlist_acquisition_scope_tables", resourceCulture);


    public static string Warn_PlaylistAcquisitionLargeSelection => ResourceManager.GetString("Warn_PlaylistAcquisitionLargeSelection", resourceCulture);


    public static string Confirm_SelectedPlaylistUrlDownload => ResourceManager.GetString("Confirm_SelectedPlaylistUrlDownload", resourceCulture);


    public static string Msg_SelectedPlaylistUrlDownloadResult => ResourceManager.GetString("Msg_SelectedPlaylistUrlDownloadResult", resourceCulture);


    public static string Warn_SelectedPlaylistUrlDownloadNoTargets => ResourceManager.GetString("Warn_SelectedPlaylistUrlDownloadNoTargets", resourceCulture);




    public static string Warn_DropInstallUnsupportedFormat => ResourceManager.GetString("Warn_DropInstallUnsupportedFormat", resourceCulture);


    public static string Warn_DropInstallIngressFailed => ResourceManager.GetString("Warn_DropInstallIngressFailed", resourceCulture);


    public static string Warn_PackageInstallUnavailable => ResourceManager.GetString("Warn_PackageInstallUnavailable", resourceCulture);

    /// <summary>競合するライブラリ操作が実行中であることを通知します。</summary>
    public static string Warn_LibraryOperationBusy => ResourceManager.GetString("Warn_LibraryOperationBusy", resourceCulture);


    public static string Confirm_SelectedPlaylistExternalPackageLookup => ResourceManager.GetString("Confirm_SelectedPlaylistExternalPackageLookup", resourceCulture);


    public static string Warn_SelectedPlaylistExternalPackageLookupNoTargets => ResourceManager.GetString("Warn_SelectedPlaylistExternalPackageLookupNoTargets", resourceCulture);


    /// <summary>対象表に取り込める未所持差分がないことを通知します。</summary>
    public static string Warn_UnownedPlaylistDiffsNoTargets => ResourceManager.GetString("Warn_UnownedPlaylistDiffsNoTargets", resourceCulture);


    /// <summary>対象表に自動収集に使える未所持譜面がないことを通知します。</summary>
    public static string Warn_UnownedPlaylistCollectionNoTargets => ResourceManager.GetString("Warn_UnownedPlaylistCollectionNoTargets", resourceCulture);


    /// <summary>自動収集の取得元がすべて無効であることを通知します。</summary>
    public static string Warn_PlaylistCollectionNoSources => ResourceManager.GetString("Warn_PlaylistCollectionNoSources", resourceCulture);


    /// <summary>有効MD5がなく自動収集から除外した明細数を表示します。</summary>
    public static string Msg_PlaylistCollectionExcludedRows => ResourceManager.GetString("Msg_PlaylistCollectionExcludedRows", resourceCulture);


    public static string Warn_ElevatedProcessDragDropLimited => ResourceManager.GetString("Warn_ElevatedProcessDragDropLimited", resourceCulture);


    public static string Warn_PendingPackageNotFound => ResourceManager.GetString("Warn_PendingPackageNotFound", resourceCulture);



    public static string Warn_PlaylistMutationStale => ResourceManager.GetString("Warn_PlaylistMutationStale", resourceCulture);


    public static string Warn_InvalidInstallPath => ResourceManager.GetString("Warn_InvalidInstallPath", resourceCulture);


    public static string Warn_InstallDirNotFound => ResourceManager.GetString("Warn_InstallDirNotFound", resourceCulture);


    public static string Warn_InstallDirMustContainBms => ResourceManager.GetString("Warn_InstallDirMustContainBms", resourceCulture);


    public static string Error_BmsFolderMergeFailed => ResourceManager.GetString("Error_BmsFolderMergeFailed", resourceCulture);


    public static string Confirm_DuplicateReinstallSkipped => ResourceManager.GetString("Confirm_DuplicateReinstallSkipped", resourceCulture);


    public static string Warn_DriveRootBmsSkipped => ResourceManager.GetString("Warn_DriveRootBmsSkipped", resourceCulture);


    public static string Error_RenameFailed => ResourceManager.GetString("Error_RenameFailed", resourceCulture);


    /// <summary>統合元・統合先にリンク（シンボリックリンク・ジャンクション）が含まれるため統合を拒否する理由です。{0}はリンクのパスです。</summary>
    public static string Warn_BmsFolderMergeLinkFound => ResourceManager.GetString("Warn_BmsFolderMergeLinkFound", resourceCulture);

    /// <summary>統合の前にリンクの有無を確認できなかったため統合を拒否する理由です。{0}は確認できなかった位置のパスです。</summary>
    public static string Warn_BmsFolderMergeLinkCheckFailed => ResourceManager.GetString("Warn_BmsFolderMergeLinkCheckFailed", resourceCulture);

    /// <summary>所持済みと記録された同じ譜面の実ファイルを確認できないため統合を見送る理由です。{0}は統合元フォルダ、{1}は実ファイルを確認できなかった統合元側の譜面のパスです。</summary>
    public static string Warn_BmsFolderMergeOwnedChartFileMissing => ResourceManager.GetString("Warn_BmsFolderMergeOwnedChartFileMissing", resourceCulture);


    public static string Warn_CannotRenameRootFolder => ResourceManager.GetString("Warn_CannotRenameRootFolder", resourceCulture);

    /// <summary>利用者登録BMSルート本体を含む移動元scopeを移動できない理由です。</summary>
    public static string Warn_CannotMoveRegisteredBmsRoot => ResourceManager.GetString("Warn_CannotMoveRegisteredBmsRoot", resourceCulture);


    public static string Warn_RenameFolderNotExists => ResourceManager.GetString("Warn_RenameFolderNotExists", resourceCulture);


    public static string Error_MoveDestRootNotFound => ResourceManager.GetString("Error_MoveDestRootNotFound", resourceCulture);


    public static string Warn_DriveRootCannotChangeRoot => ResourceManager.GetString("Warn_DriveRootCannotChangeRoot", resourceCulture);


    public static string Warn_MoveDestAlreadyExists => ResourceManager.GetString("Warn_MoveDestAlreadyExists", resourceCulture);


    public static string Error_FolderMoveFailed => ResourceManager.GetString("Error_FolderMoveFailed", resourceCulture);


    public static string Warn_RenameDestAlreadyExists => ResourceManager.GetString("Warn_RenameDestAlreadyExists", resourceCulture);

    public static string Warn_EverythingFallbackScanUsed => ResourceManager.GetString("Warn_EverythingFallbackScanUsed", resourceCulture);

    public static string Warn_FileScanSkippedIncomplete => ResourceManager.GetString("Warn_FileScanSkippedIncomplete", resourceCulture);

    public static string Warn_CatalogFileMutationRequiresFileDiff => ResourceManager.GetString("Warn_CatalogFileMutationRequiresFileDiff", resourceCulture);

    public static string Warn_CatalogFileMutationRequiresStartupScan => ResourceManager.GetString("Warn_CatalogFileMutationRequiresStartupScan", resourceCulture);

    public static string Warn_EmptyScanWithExistingDbSkipped => ResourceManager.GetString("Warn_EmptyScanWithExistingDbSkipped", resourceCulture);

    public static string Warn_no_pending_installed_only_packages => ResourceManager.GetString("Warn_no_pending_installed_only_packages", resourceCulture);

    public static string Warn_no_pending_charts => ResourceManager.GetString("Warn_no_pending_charts", resourceCulture);

    public static string Warn_estimated_install_cleanup_only_completed => ResourceManager.GetString("Warn_estimated_install_cleanup_only_completed", resourceCulture);

    public static string Warn_overwrite_pending_installed_only_packages_summary => ResourceManager.GetString("Warn_overwrite_pending_installed_only_packages_summary", resourceCulture);


    public static string Error_BmsFileMoveFailed => ResourceManager.GetString("Error_BmsFileMoveFailed", resourceCulture);


    public static string Confirm_DeleteFolderWithNoBms => ResourceManager.GetString("Confirm_DeleteFolderWithNoBms", resourceCulture);


    /// <summary>
    /// 保留削除時に、BMSが空になるフォルダをまとめて削除するかどうかの確認文言を取得します。
    /// </summary>
    public static string Confirm_DeletePendingFolderWhenNoBms => ResourceManager.GetString("Confirm_DeletePendingFolderWhenNoBms", resourceCulture);


    public static string Error_FolderOrTrashDeleteFailed => ResourceManager.GetString("Error_FolderOrTrashDeleteFailed", resourceCulture);


    public static string Error_BmsFileDeleteFailed => ResourceManager.GetString("Error_BmsFileDeleteFailed", resourceCulture);


    public static string Error_RenameDestFileNotFound => ResourceManager.GetString("Error_RenameDestFileNotFound", resourceCulture);


    public static string Error_OldPathMismatch => ResourceManager.GetString("Error_OldPathMismatch", resourceCulture);


    public static string Error_RenameDestDirNotFound => ResourceManager.GetString("Error_RenameDestDirNotFound", resourceCulture);


    public static string Error_SchemeMustBeBemusic => ResourceManager.GetString("Error_SchemeMustBeBemusic", resourceCulture);


    public static string Error_UnsupportedURI => ResourceManager.GetString("Error_UnsupportedURI", resourceCulture);


    public static string Error_UnsupportedType => ResourceManager.GetString("Error_UnsupportedType", resourceCulture);












    /// <summary>内蔵推薦方針の表示名です。</summary>
    public static string Recommended_standard => ResourceManager.GetString("Recommended_standard", resourceCulture);

    /// <summary>内蔵推薦方針の表示名です。</summary>
    public static string Recommended_unplayed_as_failed => ResourceManager.GetString("Recommended_unplayed_as_failed", resourceCulture);

    /// <summary>内蔵推薦方針の表示名です。</summary>
    public static string Recommended_failed_as_unplayed => ResourceManager.GetString("Recommended_failed_as_unplayed", resourceCulture);

    public static string RecommendFormat => ResourceManager.GetString("RecommendFormat", resourceCulture);


    /// <summary>新実力値と増減の二つの引数だけを表示する、実力更新通知本文です。</summary>
    public static string Recommend_SkillUpdatedMessage => ResourceManager.GetString("Recommend_SkillUpdatedMessage", resourceCulture);


    public static string Recommend_SkillUpdatedTitle => ResourceManager.GetString("Recommend_SkillUpdatedTitle", resourceCulture);




    /// <summary>未登録の追加出力先を参照する表と元の保存先名を案内します。</summary>
    public static string Warn_UnregisteredCustomFolderOutputBase => ResourceManager.GetString("Warn_UnregisteredCustomFolderOutputBase", resourceCulture);

    /// <summary>新しい出力の確定後に整理できなかった旧出力先と原因を表示します。</summary>
    public static string Warn_CustomFolderCleanupFailed => ResourceManager.GetString("Warn_CustomFolderCleanupFailed", resourceCulture);

    public static string Warn_CustomFolderOutputFailed => ResourceManager.GetString("Warn_CustomFolderOutputFailed", resourceCulture);


    public static string Warn_FileOrDirDeleteFailed => ResourceManager.GetString("Warn_FileOrDirDeleteFailed", resourceCulture);


    public static string Error_PlaylistAlreadyExists => ResourceManager.GetString("Error_PlaylistAlreadyExists", resourceCulture);


    public static string Playlist_import_result_title => ResourceManager.GetString("Playlist_import_result_title", resourceCulture);


    /// <summary>成功・同URL除外・同名除外・失敗の件数を、この順に表示する書式です。</summary>
    public static string Playlist_import_result_summary_format => ResourceManager.GetString("Playlist_import_result_summary_format", resourceCulture);


    public static string Playlist_import_result_skipped_header => ResourceManager.GetString("Playlist_import_result_skipped_header", resourceCulture);


    public static string Playlist_import_result_failed_header => ResourceManager.GetString("Playlist_import_result_failed_header", resourceCulture);

    public static string Beatoraja_table_url_import_result_title => ResourceManager.GetString("Beatoraja_table_url_import_result_title", resourceCulture);

    public static string Beatoraja_table_url_import_result_summary_format => ResourceManager.GetString("Beatoraja_table_url_import_result_summary_format", resourceCulture);

    public static string Beatoraja_table_url_import_result_warning_header => ResourceManager.GetString("Beatoraja_table_url_import_result_warning_header", resourceCulture);

    public static string Beatoraja_table_url_import_result_failed_header => ResourceManager.GetString("Beatoraja_table_url_import_result_failed_header", resourceCulture);

    public static string Beatoraja_table_url_import_failed_with_bmt_restore_format => ResourceManager.GetString("Beatoraja_table_url_import_failed_with_bmt_restore_format", resourceCulture);

    /// <summary>選択へ追加しなかった不正URI行を案内する書式です。</summary>
    public static string Playlist_uri_input_invalid_lines_format => ResourceManager.GetString("Playlist_uri_input_invalid_lines_format", resourceCulture);


    public static string Error_OutputDirNameEmpty => ResourceManager.GetString("Error_OutputDirNameEmpty", resourceCulture);


    public static string Error_URIMustBeAbsolute => ResourceManager.GetString("Error_URIMustBeAbsolute", resourceCulture);


    public static string Error_InvalidBackupData => ResourceManager.GetString("Error_InvalidBackupData", resourceCulture);


    public static string Error_ParseFailed => ResourceManager.GetString("Error_ParseFailed", resourceCulture);


    public static string Warn_CustomFolderOutputDirInvalid => ResourceManager.GetString("Warn_CustomFolderOutputDirInvalid", resourceCulture);


    public static string Error_InstallComponentFileNotFound => ResourceManager.GetString("Error_InstallComponentFileNotFound", resourceCulture);


    public static string Msg_merge_bms_completed => ResourceManager.GetString("Msg_merge_bms_completed", resourceCulture);


    public static string Msg_cleanup_duplicate_hash => ResourceManager.GetString("Msg_cleanup_duplicate_hash", resourceCulture);


    public static string Warn_ArchiveExtractFailed => ResourceManager.GetString("Warn_ArchiveExtractFailed", resourceCulture);


    public static string Warn_ArchiveTimestampRestoreFailed => ResourceManager.GetString("Warn_ArchiveTimestampRestoreFailed", resourceCulture);


    public static string Warn_ArchiveLastWriteTimeMissingDetail => ResourceManager.GetString("Warn_ArchiveLastWriteTimeMissingDetail", resourceCulture);

    /// <summary>暗号化されたエントリを含む書庫の拒否理由です。</summary>
    public static string Warn_ArchiveEncryptedDetail => ResourceManager.GetString("Warn_ArchiveEncryptedDetail", resourceCulture);

    /// <summary>書庫の宣言と実際のサイズが一致しない場合の拒否理由です。</summary>
    public static string Warn_ArchiveEntrySizeMismatchDetail => ResourceManager.GetString("Warn_ArchiveEntrySizeMismatchDetail", resourceCulture);

    /// <summary>Windows で使えない名前を含む書庫の拒否理由です。</summary>
    public static string Warn_ArchiveInvalidEntryNameDetail => ResourceManager.GetString("Warn_ArchiveInvalidEntryNameDetail", resourceCulture);

    /// <summary>書庫内でファイルとフォルダの展開先が一致する場合の拒否理由です。</summary>
    public static string Warn_ArchivePathTypeConflictDetail => ResourceManager.GetString("Warn_ArchivePathTypeConflictDetail", resourceCulture);

    /// <summary>展開先の外を指すパスを含む書庫の拒否理由です。</summary>
    public static string Warn_ArchiveUnsafePathDetail => ResourceManager.GetString("Warn_ArchiveUnsafePathDetail", resourceCulture);

    /// <summary>書庫の拒否理由に対象のエントリ名を添える書式です。</summary>
    public static string Warn_ArchiveDetailWithEntryName => ResourceManager.GetString("Warn_ArchiveDetailWithEntryName", resourceCulture);


    public static string Warn_ArchiveBundledSevenZipMissingDetail => ResourceManager.GetString("Warn_ArchiveBundledSevenZipMissingDetail", resourceCulture);
    public static string Warn_ArchiveExtractionDiskSpaceInsufficientDetail => ResourceManager.GetString("Warn_ArchiveExtractionDiskSpaceInsufficientDetail", resourceCulture);
    public static string SettingValidation_SectionMessageFormat => ResourceManager.GetString("SettingValidation_SectionMessageFormat", resourceCulture);

    public static string Error_InvalidTableListUri => ResourceManager.GetString("Error_InvalidTableListUri", resourceCulture);

    public static string Error_InvalidFolderNameFormat => ResourceManager.GetString("Error_InvalidFolderNameFormat", resourceCulture);

    public static string Warn_DisableShiftJisFolderNames => ResourceManager.GetString("Warn_DisableShiftJisFolderNames", resourceCulture);

    public static string Warn_EncoderExecutableNotFoundFormat => ResourceManager.GetString("Warn_EncoderExecutableNotFoundFormat", resourceCulture);

    public static string Error_LR2UnicodePathUnsupported => ResourceManager.GetString("Error_LR2UnicodePathUnsupported", resourceCulture);

    public static string Confirm_RemoveAdditionalOutputBaseReferencedFormat => ResourceManager.GetString("Confirm_RemoveAdditionalOutputBaseReferencedFormat", resourceCulture);

    public static string Error_CustomFolderOutputBaseNameEmpty => ResourceManager.GetString("Error_CustomFolderOutputBaseNameEmpty", resourceCulture);

    public static string Error_AdditionalOutputBaseNameMatchesNormalOutput => ResourceManager.GetString("Error_AdditionalOutputBaseNameMatchesNormalOutput", resourceCulture);

    public static string Error_AdditionalOutputBaseNameDuplicate => ResourceManager.GetString("Error_AdditionalOutputBaseNameDuplicate", resourceCulture);

    public static string Validation_AdditionalOutputBaseNameEmpty => ResourceManager.GetString("Validation_AdditionalOutputBaseNameEmpty", resourceCulture);

    public static string Validation_OutputBaseNameDuplicateFormat => ResourceManager.GetString("Validation_OutputBaseNameDuplicateFormat", resourceCulture);

    public static string Label_NormalOutputBaseFolder => ResourceManager.GetString("Label_NormalOutputBaseFolder", resourceCulture);

    public static string Label_AdditionalOutputBaseFolder => ResourceManager.GetString("Label_AdditionalOutputBaseFolder", resourceCulture);

    public static string Error_SjisDirectoryPathNotSelectedFormat => ResourceManager.GetString("Error_SjisDirectoryPathNotSelectedFormat", resourceCulture);

    public static string Error_SjisDirectoryPathContainsUnsupportedCharsFormat => ResourceManager.GetString("Error_SjisDirectoryPathContainsUnsupportedCharsFormat", resourceCulture);

    public static string Validation_NormalOutputBaseNameEmpty => ResourceManager.GetString("Validation_NormalOutputBaseNameEmpty", resourceCulture);

    public static string Label_NormalOutputBase => ResourceManager.GetString("Label_NormalOutputBase", resourceCulture);

    public static string Label_PreviousNormalOutputBase => ResourceManager.GetString("Label_PreviousNormalOutputBase", resourceCulture);

    public static string Label_PreviousAdditionalOutputBase => ResourceManager.GetString("Label_PreviousAdditionalOutputBase", resourceCulture);

    public static string Label_RootOutputBaseFolder => ResourceManager.GetString("Label_RootOutputBaseFolder", resourceCulture);

    public static string Validation_RootOutputBaseNameEmpty => ResourceManager.GetString("Validation_RootOutputBaseNameEmpty", resourceCulture);

    public static string Label_RootOutputBase => ResourceManager.GetString("Label_RootOutputBase", resourceCulture);

    public static string Label_PreviousRootOutputBase => ResourceManager.GetString("Label_PreviousRootOutputBase", resourceCulture);

    public static string Validation_OutputBaseNestedWithBmsRootFormat => ResourceManager.GetString("Validation_OutputBaseNestedWithBmsRootFormat", resourceCulture);

    public static string Validation_NestedBmsSearchRootPathsFormat => ResourceManager.GetString("Validation_NestedBmsSearchRootPathsFormat", resourceCulture);

    public static string Validation_NestedStandaloneBmsRootPathsFormat => ResourceManager.GetString("Validation_NestedStandaloneBmsRootPathsFormat", resourceCulture);

    public static string Validation_NestedBmsSearchRootPathLineFormat => ResourceManager.GetString("Validation_NestedBmsSearchRootPathLineFormat", resourceCulture);

    public static string Confirm_CustomFolderOutputBaseJukeboxAdoptionFormat => ResourceManager.GetString("Confirm_CustomFolderOutputBaseJukeboxAdoptionFormat", resourceCulture);

    public static string Confirm_CustomFolderOutputBaseJukeboxAdoptionConflictLineFormat => ResourceManager.GetString("Confirm_CustomFolderOutputBaseJukeboxAdoptionConflictLineFormat", resourceCulture);

    public static string Confirm_CustomFolderOutputBaseJukeboxAdoptionOmittedLineFormat => ResourceManager.GetString("Confirm_CustomFolderOutputBaseJukeboxAdoptionOmittedLineFormat", resourceCulture);

    public static string Error_ManagedCustomFolderOutputCannotBeAddedAsBmsRoot => ResourceManager.GetString("Error_ManagedCustomFolderOutputCannotBeAddedAsBmsRoot", resourceCulture);

    public static string Error_CannotRemoveBmsInstallDir => ResourceManager.GetString("Error_CannotRemoveBmsInstallDir", resourceCulture);

    public static string Error_CannotRemoveCustomFolderOutputDir => ResourceManager.GetString("Error_CannotRemoveCustomFolderOutputDir", resourceCulture);

    public static string Error_CannotRemoveAdditionalOutputBaseDir => ResourceManager.GetString("Error_CannotRemoveAdditionalOutputBaseDir", resourceCulture);

    public static string Error_CannotRemoveRootCustomFolderOutputDir => ResourceManager.GetString("Error_CannotRemoveRootCustomFolderOutputDir", resourceCulture);

    public static string Msg_LR2ConfigBackupEnabledNextStartup => ResourceManager.GetString("Msg_LR2ConfigBackupEnabledNextStartup", resourceCulture);

    public static string Error_InvalidLR2SongDbOrConfigPath => ResourceManager.GetString("Error_InvalidLR2SongDbOrConfigPath", resourceCulture);

    public static string Error_InvalidLR2ConfigStructure => ResourceManager.GetString("Error_InvalidLR2ConfigStructure", resourceCulture);

    public static string Error_InvalidStagefilePath => ResourceManager.GetString("Error_InvalidStagefilePath", resourceCulture);

    public static string Error_InvalidUBMPlayExecutablePath => ResourceManager.GetString("Error_InvalidUBMPlayExecutablePath", resourceCulture);

    public static string Error_InvalidLR2RootPath => ResourceManager.GetString("Error_InvalidLR2RootPath", resourceCulture);

    public static string Error_LR2ExecutableNotFoundFormat => ResourceManager.GetString("Error_LR2ExecutableNotFoundFormat", resourceCulture);

    public static string Error_InvalidLR2WindowSize => ResourceManager.GetString("Error_InvalidLR2WindowSize", resourceCulture);

    public static string Error_InvalidBMIIDXViewPath => ResourceManager.GetString("Error_InvalidBMIIDXViewPath", resourceCulture);

    public static string Error_CustomFolderOutputPathNotSet => ResourceManager.GetString("Error_CustomFolderOutputPathNotSet", resourceCulture);

    public static string Error_CustomFolderRootOutputPathNotSet => ResourceManager.GetString("Error_CustomFolderRootOutputPathNotSet", resourceCulture);

    public static string Error_TableListUrlNotSet => ResourceManager.GetString("Error_TableListUrlNotSet", resourceCulture);

    public static string Error_LR2BackupPathNotSet => ResourceManager.GetString("Error_LR2BackupPathNotSet", resourceCulture);

    public static string Error_OutputFolderNameEmptyOrDuplicateChangePlaylist => ResourceManager.GetString("Error_OutputFolderNameEmptyOrDuplicateChangePlaylist", resourceCulture);

    public static string Error_InvalidPageUriAbsoluteRequired => ResourceManager.GetString("Error_InvalidPageUriAbsoluteRequired", resourceCulture);

    public static string Error_InvalidHeaderUri => ResourceManager.GetString("Error_InvalidHeaderUri", resourceCulture);

    public static string Error_InvalidDataUri => ResourceManager.GetString("Error_InvalidDataUri", resourceCulture);

    public static string Error_InvalidPageOrHeaderUri => ResourceManager.GetString("Error_InvalidPageOrHeaderUri", resourceCulture);

    public static string Confirm_EnablePlaylistSyncModeLoseLocalChanges => ResourceManager.GetString("Confirm_EnablePlaylistSyncModeLoseLocalChanges", resourceCulture);

    public static string Confirm_DisablePlaylistSyncModeRemoteChangesNotApplied => ResourceManager.GetString("Confirm_DisablePlaylistSyncModeRemoteChangesNotApplied", resourceCulture);

    /// <summary>出力名へパスを入力した場合の訂正理由を取得します。</summary>
    public static string Error_OutputFolderNameMustBeSingleName => ResourceManager.GetString("Error_OutputFolderNameMustBeSingleName", resourceCulture);

    public static string Error_OutputFolderNameEmptyOrDuplicateCheckInput => ResourceManager.GetString("Error_OutputFolderNameEmptyOrDuplicateCheckInput", resourceCulture);

    public static string Statusbar_progress_phase_playlist_loading => ResourceManager.GetString("Statusbar_progress_phase_playlist_loading", resourceCulture);

    public static string Statusbar_progress_detail_separator_format => ResourceManager.GetString("Statusbar_progress_detail_separator_format", resourceCulture);

    public static string Msg_failed_rename_playlist_folder => ResourceManager.GetString("Msg_failed_rename_playlist_folder", resourceCulture);

    public static string UpdateDialog_Title => ResourceManager.GetString("UpdateDialog_Title", resourceCulture);

    public static string UpdateDialog_Message_Format => ResourceManager.GetString("UpdateDialog_Message_Format", resourceCulture);

    public static string UpdateDialog_CurrentVersion => ResourceManager.GetString("UpdateDialog_CurrentVersion", resourceCulture);

    public static string UpdateDialog_LatestVersion => ResourceManager.GetString("UpdateDialog_LatestVersion", resourceCulture);

    public static string UpdateDialog_Package => ResourceManager.GetString("UpdateDialog_Package", resourceCulture);

    public static string UpdateDialog_PackageAppOnly => ResourceManager.GetString("UpdateDialog_PackageAppOnly", resourceCulture);

    public static string UpdateDialog_PackageAppOnlyDescription => ResourceManager.GetString("UpdateDialog_PackageAppOnlyDescription", resourceCulture);

    public static string UpdateDialog_PackageWithMetadata => ResourceManager.GetString("UpdateDialog_PackageWithMetadata", resourceCulture);

    public static string UpdateDialog_PackageWithMetadataDescription => ResourceManager.GetString("UpdateDialog_PackageWithMetadataDescription", resourceCulture);

    public static string Statusbar_progress_update_download_format => ResourceManager.GetString("Statusbar_progress_update_download_format", resourceCulture);

    public static string Statusbar_progress_update_waiting_initialization => ResourceManager.GetString("Statusbar_progress_update_waiting_initialization", resourceCulture);

    public static string UpdateDialog_UpdateButton => ResourceManager.GetString("UpdateDialog_UpdateButton", resourceCulture);

    public static string UpdateDialog_ReleasePageButton => ResourceManager.GetString("UpdateDialog_ReleasePageButton", resourceCulture);

    /// <summary>更新のダウンロードまたは起動の失敗を知らせる本文の書式を取得します。{0} は例外のメッセージです。</summary>
    public static string UpdateDialog_FailedMessage_Format => ResourceManager.GetString("UpdateDialog_FailedMessage_Format", resourceCulture);

    /// <summary>更新失敗の通知の見出しを取得します。</summary>
    public static string UpdateDialog_FailedTitle => ResourceManager.GetString("UpdateDialog_FailedTitle", resourceCulture);

    public static string AudioDeviceDefault => ResourceManager.GetString("AudioDeviceDefault", resourceCulture);

    public static string AudioDeviceUnavailableFormat => ResourceManager.GetString("AudioDeviceUnavailableFormat", resourceCulture);

    public static string AudioDeviceTestSucceeded => ResourceManager.GetString("AudioDeviceTestSucceeded", resourceCulture);

    public static string AudioDeviceTestPlaybackFailureReason => ResourceManager.GetString("AudioDeviceTestPlaybackFailureReason", resourceCulture);

    public static string AudioDeviceTestResultDetailsFormat => ResourceManager.GetString("AudioDeviceTestResultDetailsFormat", resourceCulture);

    public static string AudioDeviceTestStreamProgressFailureReason => ResourceManager.GetString("AudioDeviceTestStreamProgressFailureReason", resourceCulture);

    public static string AudioDeviceTestFallbackReason => ResourceManager.GetString("AudioDeviceTestFallbackReason", resourceCulture);

    public static string AudioDeviceTestInitializationErrorFormat => ResourceManager.GetString("AudioDeviceTestInitializationErrorFormat", resourceCulture);

    public static string AudioDeviceTestTestSoundUnavailableReason => ResourceManager.GetString("AudioDeviceTestTestSoundUnavailableReason", resourceCulture);

    public static string AudioDeviceTestPlayerCreationFailureReason => ResourceManager.GetString("AudioDeviceTestPlayerCreationFailureReason", resourceCulture);

    public static string AudioDeviceTestInvalidDurationReason => ResourceManager.GetString("AudioDeviceTestInvalidDurationReason", resourceCulture);

    public static string AudioDeviceTestPlaybackPositionFailureReason => ResourceManager.GetString("AudioDeviceTestPlaybackPositionFailureReason", resourceCulture);

    public static string AudioDeviceTestPlaybackStoppedEarlyReason => ResourceManager.GetString("AudioDeviceTestPlaybackStoppedEarlyReason", resourceCulture);

    public static string AudioDeviceTestRateFailureReason => ResourceManager.GetString("AudioDeviceTestRateFailureReason", resourceCulture);

    public static string AudioDeviceTestObservationTimeoutReason => ResourceManager.GetString("AudioDeviceTestObservationTimeoutReason", resourceCulture);

    public static string AudioDeviceTestUnexpectedFailureReason => ResourceManager.GetString("AudioDeviceTestUnexpectedFailureReason", resourceCulture);

    public static string AudioDeviceTestStartButton => ResourceManager.GetString("AudioDeviceTestStartButton", resourceCulture);

    public static string AudioDeviceTechnicalDetails => ResourceManager.GetString("AudioDeviceTechnicalDetails", resourceCulture);

    public static string AudioOutputSelectionResetMessage => ResourceManager.GetString("AudioOutputSelectionResetMessage", resourceCulture);

    public static string AudioSampleRateSelectionResetMessage => ResourceManager.GetString("AudioSampleRateSelectionResetMessage", resourceCulture);

    public static string AudioDeviceCapabilityQueryInProgress => ResourceManager.GetString("AudioDeviceCapabilityQueryInProgress", resourceCulture);

    public static string AudioDeviceCapabilityNotQueried => ResourceManager.GetString("AudioDeviceCapabilityNotQueried", resourceCulture);

    public static string AudioDeviceCapabilityUnsupported => ResourceManager.GetString("AudioDeviceCapabilityUnsupported", resourceCulture);

    public static string AudioDeviceCapabilityFailed => ResourceManager.GetString("AudioDeviceCapabilityFailed", resourceCulture);

    public static string AudioDeviceCapabilityBusy => ResourceManager.GetString("AudioDeviceCapabilityBusy", resourceCulture);

    public static string AudioDeviceCapabilityUnsupportedChoice => ResourceManager.GetString("AudioDeviceCapabilityUnsupportedChoice", resourceCulture);

    public static string AudioDeviceCapabilityUnqueriedChoice => ResourceManager.GetString("AudioDeviceCapabilityUnqueriedChoice", resourceCulture);

    public static string AudioDeviceCapabilityUnavailableChoiceFormat => ResourceManager.GetString("AudioDeviceCapabilityUnavailableChoiceFormat", resourceCulture);

    public static string AudioDeviceCapabilityAuto => ResourceManager.GetString("AudioDeviceCapabilityAuto", resourceCulture);

    public static string AudioDeviceCapabilityFormatFormat => ResourceManager.GetString("AudioDeviceCapabilityFormatFormat", resourceCulture);

    public static string AudioDeviceCapabilityStereoFormatsFormat => ResourceManager.GetString("AudioDeviceCapabilityStereoFormatsFormat", resourceCulture);

    public static string AudioDeviceCapabilitySharedRateFormat => ResourceManager.GetString("AudioDeviceCapabilitySharedRateFormat", resourceCulture);

    public static string AudioDeviceCapabilityPrecisionFormat => ResourceManager.GetString("AudioDeviceCapabilityPrecisionFormat", resourceCulture);

    public static string AudioDeviceCapabilityPrecisionPairFormat => ResourceManager.GetString("AudioDeviceCapabilityPrecisionPairFormat", resourceCulture);

    public static string AudioDeviceCapabilityPrecisionUnknown => ResourceManager.GetString("AudioDeviceCapabilityPrecisionUnknown", resourceCulture);

    public static string AudioSampleRateOptionFormat => ResourceManager.GetString("AudioSampleRateOptionFormat", resourceCulture);

    public static string AudioSampleFormat8Bit => ResourceManager.GetString("AudioSampleFormat8Bit", resourceCulture);

    public static string AudioSampleFormat16Bit => ResourceManager.GetString("AudioSampleFormat16Bit", resourceCulture);

    public static string AudioSampleFormat24Bit => ResourceManager.GetString("AudioSampleFormat24Bit", resourceCulture);

    public static string AudioSampleFormat32Bit => ResourceManager.GetString("AudioSampleFormat32Bit", resourceCulture);

    public static string AudioSampleFormatFloat32 => ResourceManager.GetString("AudioSampleFormatFloat32", resourceCulture);

    public static string Operation_Mode_Standalone => ResourceManager.GetString("Operation_Mode_Standalone", resourceCulture);
    public static string Operation_Mode_LR2 => ResourceManager.GetString("Operation_Mode_LR2", resourceCulture);
    public static string LR2_integration => ResourceManager.GetString("LR2_integration", resourceCulture);
    public static string Settings_appearance_theme_description => ResourceManager.GetString("Settings_appearance_theme_description", resourceCulture);
    public static string Settings_appearance_font_description => ResourceManager.GetString("Settings_appearance_font_description", resourceCulture);
    public static string Settings_appearance_table_description => ResourceManager.GetString("Settings_appearance_table_description", resourceCulture);
    public static string Settings_player_executable_path => ResourceManager.GetString("Settings_player_executable_path", resourceCulture);
    public static string Settings_player_lr2_description => ResourceManager.GetString("Settings_player_lr2_description", resourceCulture);
    public static string Settings_audio_output_description => ResourceManager.GetString("Settings_audio_output_description", resourceCulture);
    public static string Settings_audio_advanced => ResourceManager.GetString("Settings_audio_advanced", resourceCulture);
    public static string Settings_recording_format_description => ResourceManager.GetString("Settings_recording_format_description", resourceCulture);
    public static string Settings_token_artist => ResourceManager.GetString("Settings_token_artist", resourceCulture);
    public static string Settings_token_title => ResourceManager.GetString("Settings_token_title", resourceCulture);
    public static string Settings_token_genre => ResourceManager.GetString("Settings_token_genre", resourceCulture);
    public static string Settings_token_number => ResourceManager.GetString("Settings_token_number", resourceCulture);
    public static string Settings_token_file => ResourceManager.GetString("Settings_token_file", resourceCulture);
    public static string Settings_token_hash => ResourceManager.GetString("Settings_token_hash", resourceCulture);
    public static string Settings_library_composition_description => ResourceManager.GetString("Settings_library_composition_description", resourceCulture);
    public static string Settings_standalone_description => ResourceManager.GetString("Settings_standalone_description", resourceCulture);
    public static string Settings_lr2_linked_description => ResourceManager.GetString("Settings_lr2_linked_description", resourceCulture);
    public static string Settings_bms_directories_description => ResourceManager.GetString("Settings_bms_directories_description", resourceCulture);
    public static string Settings_list_drag_drop_hint => ResourceManager.GetString("Settings_list_drag_drop_hint", resourceCulture);
    public static string Settings_lr2_paths_description => ResourceManager.GetString("Settings_lr2_paths_description", resourceCulture);
    public static string Settings_path_detected_from_lr2_root => ResourceManager.GetString("Settings_path_detected_from_lr2_root", resourceCulture);
    public static string Settings_path_detected_from_individual_setting => ResourceManager.GetString("Settings_path_detected_from_individual_setting", resourceCulture);
    public static string Settings_path_missing => ResourceManager.GetString("Settings_path_missing", resourceCulture);
    public static string Settings_lr2_individual_path_warning => ResourceManager.GetString("Settings_lr2_individual_path_warning", resourceCulture);
    public static string Enable => ResourceManager.GetString("Enable", resourceCulture);
    public static string Install_shift_jis_description => ResourceManager.GetString("Install_shift_jis_description", resourceCulture);
    public static string Settings_danger_zone => ResourceManager.GetString("Settings_danger_zone", resourceCulture);
    public static string Settings_danger_zone_description => ResourceManager.GetString("Settings_danger_zone_description", resourceCulture);
    public static string Settings_uninstall_application_data => ResourceManager.GetString("Settings_uninstall_application_data", resourceCulture);
    public static string About_application_icon => ResourceManager.GetString("About_application_icon", resourceCulture);
    public static string About_application_name => ResourceManager.GetString("About_application_name", resourceCulture);
    public static string About_release_notes_button => ResourceManager.GetString("About_release_notes_button", resourceCulture);
    public static string About_license_and_credits => ResourceManager.GetString("About_license_and_credits", resourceCulture);
    public static string About_original_credit => ResourceManager.GetString("About_original_credit", resourceCulture);
    public static string About_fork_credit => ResourceManager.GetString("About_fork_credit", resourceCulture);
    public static string About_mit_license_link => ResourceManager.GetString("About_mit_license_link", resourceCulture);

    /// <summary>アプリが利用する FFmpeg のライセンスと対応ソースへの案内を取得します。</summary>
    public static string About_ffmpeg_license_link => ResourceManager.GetString("About_ffmpeg_license_link", resourceCulture);

    public static string About_links => ResourceManager.GetString("About_links", resourceCulture);
    public static string About_project_link => ResourceManager.GetString("About_project_link", resourceCulture);
    public static string About_original_site_link => ResourceManager.GetString("About_original_site_link", resourceCulture);
    public static string About_version_format => ResourceManager.GetString("About_version_format", resourceCulture);
    public static string About_build_format => ResourceManager.GetString("About_build_format", resourceCulture);
    public static string GitHubStarPrompt_title => ResourceManager.GetString("GitHubStarPrompt_title", resourceCulture);
    public static string GitHubStarPrompt_message => ResourceManager.GetString("GitHubStarPrompt_message", resourceCulture);
    public static string GitHubStarPrompt_star_button => ResourceManager.GetString("GitHubStarPrompt_star_button", resourceCulture);
    public static string GitHubStarPrompt_later_button => ResourceManager.GetString("GitHubStarPrompt_later_button", resourceCulture);
    public static string GitHubStarPrompt_never_button => ResourceManager.GetString("GitHubStarPrompt_never_button", resourceCulture);

    public static string RightClick_actions => ResourceManager.GetString("RightClick_actions", resourceCulture);
    public static string RightClick_web_actions => ResourceManager.GetString("RightClick_web_actions", resourceCulture);
    public static string RightClick_web_actions_description => ResourceManager.GetString("RightClick_web_actions_description", resourceCulture);
    public static string RightClick_program_actions => ResourceManager.GetString("RightClick_program_actions", resourceCulture);

    /// <summary>コンテキストメニューからプログラムを開く項目名を表示します。</summary>
    public static string RightClick_open_with_program => ResourceManager.GetString("RightClick_open_with_program", resourceCulture);

    public static string RightClick_program_actions_description => ResourceManager.GetString("RightClick_program_actions_description", resourceCulture);
    public static string RightClick_add => ResourceManager.GetString("RightClick_add", resourceCulture);
    public static string RightClick_delete => ResourceManager.GetString("RightClick_delete", resourceCulture);
    public static string RightClick_move_up => ResourceManager.GetString("RightClick_move_up", resourceCulture);
    public static string RightClick_move_down => ResourceManager.GetString("RightClick_move_down", resourceCulture);
    public static string RightClick_restore_defaults => ResourceManager.GetString("RightClick_restore_defaults", resourceCulture);
    public static string RightClick_name => ResourceManager.GetString("RightClick_name", resourceCulture);
    public static string RightClick_url => ResourceManager.GetString("RightClick_url", resourceCulture);
    public static string RightClick_name_required => ResourceManager.GetString("RightClick_name_required", resourceCulture);
    public static string RightClick_url_required => ResourceManager.GetString("RightClick_url_required", resourceCulture);
    /// <summary>実行ファイル未選択時の検証メッセージを表示します。</summary>
    public static string RightClick_executable_required => ResourceManager.GetString("RightClick_executable_required", resourceCulture);
    /// <summary>実行ファイルが絶対パスでない場合の検証メッセージを表示します。</summary>
    public static string RightClick_executable_absolute_required => ResourceManager.GetString("RightClick_executable_absolute_required", resourceCulture);
    /// <summary>引数テンプレート未入力時の検証メッセージを表示します。</summary>
    public static string RightClick_arguments_required => ResourceManager.GetString("RightClick_arguments_required", resourceCulture);
    /// <summary>引数テンプレートに譜面パス placeholder がない場合の検証メッセージを表示します。</summary>
    public static string RightClick_arguments_file_path_required => ResourceManager.GetString("RightClick_arguments_file_path_required", resourceCulture);
    /// <summary>引数テンプレートに未知の placeholder がある場合の検証メッセージを表示します。</summary>
    public static string RightClick_arguments_unknown_placeholder => ResourceManager.GetString("RightClick_arguments_unknown_placeholder", resourceCulture);
    /// <summary>引数テンプレートの placeholder が対応していない場合の検証メッセージを表示します。</summary>
    public static string RightClick_arguments_unbalanced_placeholder => ResourceManager.GetString("RightClick_arguments_unbalanced_placeholder", resourceCulture);
    /// <summary>引数テンプレートの二重引用符が対応していない場合の検証メッセージを表示します。</summary>
    public static string RightClick_arguments_unbalanced_quote => ResourceManager.GetString("RightClick_arguments_unbalanced_quote", resourceCulture);
    public static string RightClick_chart_kind => ResourceManager.GetString("RightClick_chart_kind", resourceCulture);
    public static string RightClick_enabled => ResourceManager.GetString("RightClick_enabled", resourceCulture);
    public static string RightClick_chart_kind_bms => ResourceManager.GetString("RightClick_chart_kind_bms", resourceCulture);
    public static string RightClick_chart_kind_bmson => ResourceManager.GetString("RightClick_chart_kind_bmson", resourceCulture);
    public static string RightClick_chart_kind_both => ResourceManager.GetString("RightClick_chart_kind_both", resourceCulture);
    public static string RightClick_executable => ResourceManager.GetString("RightClick_executable", resourceCulture);
    public static string RightClick_arguments => ResourceManager.GetString("RightClick_arguments", resourceCulture);
    public static string RightClick_executable_picker_title => ResourceManager.GetString("RightClick_executable_picker_title", resourceCulture);
    public static string RightClick_executable_filter => ResourceManager.GetString("RightClick_executable_filter", resourceCulture);
    public static string RightClick_settings_invalid => ResourceManager.GetString("RightClick_settings_invalid", resourceCulture);
    public static string RightClick_settings_invalid_format => ResourceManager.GetString("RightClick_settings_invalid_format", resourceCulture);
    public static string RightClick_settings_validation_error_format => ResourceManager.GetString("RightClick_settings_validation_error_format", resourceCulture);

    /// <summary>選択した項目が stale または利用不能であることを表示します。</summary>
    public static string RightClick_external_action_unavailable => ResourceManager.GetString("RightClick_external_action_unavailable", resourceCulture);

    /// <summary>不正な右クリック設定によって項目を開けないことを表示します。</summary>
    public static string RightClick_external_settings_invalid => ResourceManager.GetString("RightClick_external_settings_invalid", resourceCulture);

    /// <summary>Webページを開けない場合の失敗を表示します。</summary>
    public static string RightClick_external_web_launch_failed => ResourceManager.GetString("RightClick_external_web_launch_failed", resourceCulture);

    /// <summary>設定されたプログラム実行ファイルが見つからない場合を表示します。</summary>
    public static string RightClick_external_program_executable_missing => ResourceManager.GetString("RightClick_external_program_executable_missing", resourceCulture);

    /// <summary>起動対象の譜面ファイルが見つからない場合を表示します。</summary>
    public static string RightClick_external_program_chart_missing => ResourceManager.GetString("RightClick_external_program_chart_missing", resourceCulture);

    /// <summary>プログラム起動の一般的な失敗を表示します。</summary>
    public static string RightClick_external_program_launch_failed => ResourceManager.GetString("RightClick_external_program_launch_failed", resourceCulture);

    /// <summary>外部同期と参照元 URI の関係の説明を表示します。</summary>
    public static string PlaylistProp_sync_description => ResourceManager.GetString("PlaylistProp_sync_description", resourceCulture);

    /// <summary>フォルダ内ソートの説明を表示します。</summary>
    public static string PlaylistProp_sort_description => ResourceManager.GetString("PlaylistProp_sort_description", resourceCulture);

    /// <summary>フォルダ順序の手動編集の説明を表示します。</summary>
    public static string PlaylistProp_folder_order_description => ResourceManager.GetString("PlaylistProp_folder_order_description", resourceCulture);

    /// <summary>カスタムフォルダの出力先の説明を表示します。</summary>
    public static string PlaylistProp_output_description => ResourceManager.GetString("PlaylistProp_output_description", resourceCulture);

    /// <summary>Opens the local playlist lamp viewer from a context menu.</summary>
    public static string Open_lamp_viewer => ResourceManager.GetString("Open_lamp_viewer", resourceCulture);

    /// <summary>Format for a playlist lamp viewer window title.</summary>
    public static string PlaylistLampViewer_title_format => ResourceManager.GetString("PlaylistLampViewer_title_format", resourceCulture);

    /// <summary>Total-chart card label.</summary>
    public static string PlaylistLampViewer_total => ResourceManager.GetString("PlaylistLampViewer_total", resourceCulture);

    /// <summary>Owned-chart card label.</summary>
    public static string PlaylistLampViewer_owned => ResourceManager.GetString("PlaylistLampViewer_owned", resourceCulture);

    /// <summary>Missing-chart card label.</summary>
    public static string PlaylistLampViewer_missing => ResourceManager.GetString("PlaylistLampViewer_missing", resourceCulture);

    /// <summary>Ownership-rate card label.</summary>
    public static string PlaylistLampViewer_ownership_rate => ResourceManager.GetString("PlaylistLampViewer_ownership_rate", resourceCulture);

    /// <summary>Played-chart card label.</summary>
    public static string PlaylistLampViewer_played => ResourceManager.GetString("PlaylistLampViewer_played", resourceCulture);

    /// <summary>No-play card label.</summary>
    public static string PlaylistLampViewer_no_play => ResourceManager.GetString("PlaylistLampViewer_no_play", resourceCulture);

    /// <summary>Play-rate card label.</summary>
    public static string PlaylistLampViewer_play_rate => ResourceManager.GetString("PlaylistLampViewer_play_rate", resourceCulture);

    /// <summary>Score-source card label.</summary>
    public static string PlaylistLampViewer_score_source => ResourceManager.GetString("PlaylistLampViewer_score_source", resourceCulture);

    /// <summary>Playlist-last-update card label.</summary>
    public static string PlaylistLampViewer_playlist_last_update => ResourceManager.GetString("PlaylistLampViewer_playlist_last_update", resourceCulture);

    /// <summary>Average EX-rate card label.</summary>
    public static string PlaylistLampViewer_average_ex_rate => ResourceManager.GetString("PlaylistLampViewer_average_ex_rate", resourceCulture);

    /// <summary>Clear-rate card label.</summary>
    public static string PlaylistLampViewer_clear_rate => ResourceManager.GetString("PlaylistLampViewer_clear_rate", resourceCulture);

    /// <summary>Clear-lamp graph label.</summary>
    public static string PlaylistLampViewer_clear_lamp => ResourceManager.GetString("PlaylistLampViewer_clear_lamp", resourceCulture);

    /// <summary>DJ-level graph label.</summary>
    public static string PlaylistLampViewer_rank_lamp => ResourceManager.GetString("PlaylistLampViewer_rank_lamp", resourceCulture);

    /// <summary>Localized unavailable-value label.</summary>
    public static string PlaylistLampViewer_unavailable => ResourceManager.GetString("PlaylistLampViewer_unavailable", resourceCulture);

    /// <summary>Localized selected-state label.</summary>
    public static string PlaylistLampViewer_selected => ResourceManager.GetString("PlaylistLampViewer_selected", resourceCulture);

    /// <summary>Localized unselected-state label.</summary>
    public static string PlaylistLampViewer_not_selected => ResourceManager.GetString("PlaylistLampViewer_not_selected", resourceCulture);

    /// <summary>ランプ統計の補助表示と読み上げでラベル・値を連結する翻訳書式です。</summary>
    public static string PlaylistLampViewer_statistic_detail_format => ResourceManager.GetString("PlaylistLampViewer_statistic_detail_format", resourceCulture);

    /// <summary>Localized segment detail format.</summary>
    public static string PlaylistLampViewer_segment_detail_format => ResourceManager.GetString("PlaylistLampViewer_segment_detail_format", resourceCulture);

    /// <summary>Localized segment detail format using an already-adaptive percentage.</summary>
    public static string PlaylistLampViewer_segment_detail_adaptive_format => ResourceManager.GetString("PlaylistLampViewer_segment_detail_adaptive_format", resourceCulture);

    /// <summary>Localized segment detail format for unavailable percentages.</summary>
    public static string PlaylistLampViewer_segment_unavailable_detail_format => ResourceManager.GetString("PlaylistLampViewer_segment_unavailable_detail_format", resourceCulture);

    /// <summary>小数点を固定して使う、小数2桁・桁区切りなしの翻訳済み割合書式です。</summary>
    public static string PlaylistLampViewer_percentage_format => ResourceManager.GetString("PlaylistLampViewer_percentage_format", resourceCulture);

    /// <summary>Localized lower-bound format for a positive percentage below display precision.</summary>
    public static string PlaylistLampViewer_percentage_less_than_format => ResourceManager.GetString("PlaylistLampViewer_percentage_less_than_format", resourceCulture);

    /// <summary>LR2 score-source label.</summary>
    public static string PlaylistLampViewer_source_lr2 => ResourceManager.GetString("PlaylistLampViewer_source_lr2", resourceCulture);

    /// <summary>beatoraja score-source label.</summary>
    public static string PlaylistLampViewer_source_beatoraja => ResourceManager.GetString("PlaylistLampViewer_source_beatoraja", resourceCulture);

    /// <summary>No-score-source label.</summary>
    public static string PlaylistLampViewer_source_none => ResourceManager.GetString("PlaylistLampViewer_source_none", resourceCulture);

    /// <summary>Localized score-source status format.</summary>
    public static string PlaylistLampViewer_source_status_format => ResourceManager.GetString("PlaylistLampViewer_source_status_format", resourceCulture);

    /// <summary>Localized score-source failure value.</summary>
    public static string PlaylistLampViewer_source_failed => ResourceManager.GetString("PlaylistLampViewer_source_failed", resourceCulture);

    /// <summary>Localized initial aggregation failure dialog text.</summary>
    public static string PlaylistLampViewer_initial_failure => ResourceManager.GetString("PlaylistLampViewer_initial_failure", resourceCulture);

    /// <summary>Localized initial deleted-playlist dialog text.</summary>
    public static string PlaylistLampViewer_initial_deleted => ResourceManager.GetString("PlaylistLampViewer_initial_deleted", resourceCulture);

    /// <summary>Localized live aggregation failure dialog text.</summary>
    public static string PlaylistLampViewer_live_failure => ResourceManager.GetString("PlaylistLampViewer_live_failure", resourceCulture);

    /// <summary>Localized aggregation failure dialog title.</summary>
    public static string PlaylistLampViewer_failure_title => ResourceManager.GetString("PlaylistLampViewer_failure_title", resourceCulture);

    /// <summary>MAX clear label.</summary>
    public static string PlaylistLampViewer_clear_max => ResourceManager.GetString("PlaylistLampViewer_clear_max", resourceCulture);

    /// <summary>PERFECT clear label.</summary>
    public static string PlaylistLampViewer_clear_perfect => ResourceManager.GetString("PlaylistLampViewer_clear_perfect", resourceCulture);

    /// <summary>FC clear label.</summary>
    public static string PlaylistLampViewer_clear_fc => ResourceManager.GetString("PlaylistLampViewer_clear_fc", resourceCulture);

    /// <summary>EXHARD clear label.</summary>
    public static string PlaylistLampViewer_clear_exhard => ResourceManager.GetString("PlaylistLampViewer_clear_exhard", resourceCulture);

    /// <summary>HARD clear label.</summary>
    public static string PlaylistLampViewer_clear_hard => ResourceManager.GetString("PlaylistLampViewer_clear_hard", resourceCulture);

    /// <summary>NORMAL clear label.</summary>
    public static string PlaylistLampViewer_clear_normal => ResourceManager.GetString("PlaylistLampViewer_clear_normal", resourceCulture);

    /// <summary>EASY clear label.</summary>
    public static string PlaylistLampViewer_clear_easy => ResourceManager.GetString("PlaylistLampViewer_clear_easy", resourceCulture);

    /// <summary>ASSIST clear label.</summary>
    public static string PlaylistLampViewer_clear_assist => ResourceManager.GetString("PlaylistLampViewer_clear_assist", resourceCulture);

    /// <summary>FAILED clear label.</summary>
    public static string PlaylistLampViewer_clear_failed => ResourceManager.GetString("PlaylistLampViewer_clear_failed", resourceCulture);

    /// <summary>No-play clear label.</summary>
    public static string PlaylistLampViewer_clear_np => ResourceManager.GetString("PlaylistLampViewer_clear_np", resourceCulture);

    /// <summary>AAA rank label.</summary>
    public static string PlaylistLampViewer_rank_aaa => ResourceManager.GetString("PlaylistLampViewer_rank_aaa", resourceCulture);

    /// <summary>AA rank label.</summary>
    public static string PlaylistLampViewer_rank_aa => ResourceManager.GetString("PlaylistLampViewer_rank_aa", resourceCulture);

    /// <summary>A rank label.</summary>
    public static string PlaylistLampViewer_rank_a => ResourceManager.GetString("PlaylistLampViewer_rank_a", resourceCulture);

    /// <summary>B rank label.</summary>
    public static string PlaylistLampViewer_rank_b => ResourceManager.GetString("PlaylistLampViewer_rank_b", resourceCulture);

    /// <summary>C rank label.</summary>
    public static string PlaylistLampViewer_rank_c => ResourceManager.GetString("PlaylistLampViewer_rank_c", resourceCulture);

    /// <summary>D rank label.</summary>
    public static string PlaylistLampViewer_rank_d => ResourceManager.GetString("PlaylistLampViewer_rank_d", resourceCulture);

    /// <summary>E rank label.</summary>
    public static string PlaylistLampViewer_rank_e => ResourceManager.GetString("PlaylistLampViewer_rank_e", resourceCulture);

    /// <summary>F rank label.</summary>
    public static string PlaylistLampViewer_rank_f => ResourceManager.GetString("PlaylistLampViewer_rank_f", resourceCulture);

    /// <summary>No-play rank label.</summary>
    public static string PlaylistLampViewer_rank_np => ResourceManager.GetString("PlaylistLampViewer_rank_np", resourceCulture);

    /// <summary>Historical score as-of label.</summary>
    public static string PlaylistLampViewer_as_of => ResourceManager.GetString("PlaylistLampViewer_as_of", resourceCulture);

    /// <summary>ランプビューアの割合表示。</summary>
    public static string PlaylistLampViewer_percentage_mode => ResourceManager.GetString("PlaylistLampViewer_percentage_mode", resourceCulture);

    /// <summary>ランプビューアの曲数表示。</summary>
    public static string PlaylistLampViewer_count_mode => ResourceManager.GetString("PlaylistLampViewer_count_mode", resourceCulture);

    /// <summary>Latest score selection label.</summary>
    public static string PlaylistLampViewer_latest => ResourceManager.GetString("PlaylistLampViewer_latest", resourceCulture);

    internal Resources()
    {
    }
    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_Title => ResourceManager.GetString("LibraryChartRemovalReport_Title", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_Counts => ResourceManager.GetString("LibraryChartRemovalReport_Counts", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_CatalogNotAttempted => ResourceManager.GetString("LibraryChartRemovalReport_CatalogNotAttempted", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_CatalogDurable => ResourceManager.GetString("LibraryChartRemovalReport_CatalogDurable", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_CatalogUnconfirmed => ResourceManager.GetString("LibraryChartRemovalReport_CatalogUnconfirmed", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_FinalizationFailed => ResourceManager.GetString("LibraryChartRemovalReport_FinalizationFailed", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_Targets => ResourceManager.GetString("LibraryChartRemovalReport_Targets", resourceCulture);

    /// <summary>Localized library deletion result text.</summary>
    public static string LibraryChartRemovalReport_Guidance => ResourceManager.GetString("LibraryChartRemovalReport_Guidance", resourceCulture);

    public static string FileDbMutationReport_Title => ResourceManager.GetString("FileDbMutationReport_Title", resourceCulture);

    public static string FileDbMutationReport_Operation => ResourceManager.GetString("FileDbMutationReport_Operation", resourceCulture);

    public static string LibraryMutationSessionReport_Counts => ResourceManager.GetString("LibraryMutationSessionReport_Counts", resourceCulture);

    public static string FileDbMutationReport_TerminalFailure => ResourceManager.GetString("FileDbMutationReport_TerminalFailure", resourceCulture);

    public static string FileDbMutationReport_CandidatePaths => ResourceManager.GetString("FileDbMutationReport_CandidatePaths", resourceCulture);

    public static string FileDbMutationReport_Error => ResourceManager.GetString("FileDbMutationReport_Error", resourceCulture);

    public static string FileDbMutationReport_Guidance => ResourceManager.GetString("FileDbMutationReport_Guidance", resourceCulture);

    public static string FileDbMutationReport_Rename => ResourceManager.GetString("FileDbMutationReport_Rename", resourceCulture);

    public static string FileDbMutationReport_Move => ResourceManager.GetString("FileDbMutationReport_Move", resourceCulture);

    public static string FileDbMutationReport_Merge => ResourceManager.GetString("FileDbMutationReport_Merge", resourceCulture);

    /// <summary>統合確定後のリソース再検査が未完了であることを示すローカライズ済み表示。</summary>
    public static string Error_MergePostCommitMaintenanceIncomplete => ResourceManager.GetString("Error_MergePostCommitMaintenanceIncomplete", resourceCulture);

    /// <summary>宛先型衝突のローカライズ済み要約。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_Counts => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_Counts", resourceCulture);

    /// <summary>宛先型衝突後に確定した対象数のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_Successes => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_Successes", resourceCulture);

    /// <summary>宛先型衝突に伴う cleanup 失敗数のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_Cleanup => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_Cleanup", resourceCulture);

    /// <summary>宛先型衝突の理由を示すローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_Reason => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_Reason", resourceCulture);

    /// <summary>宛先型衝突の詳細を示すローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_Detail => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_Detail", resourceCulture);

    /// <summary>省略した宛先型衝突数のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_More => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_More", resourceCulture);

    /// <summary>宛先型衝突時の案内を示すローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_Guidance => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_Guidance", resourceCulture);

    /// <summary>マージ時の宛先型衝突タイトルのローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_MergeTitle => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_MergeTitle", resourceCulture);

    /// <summary>マージ時の宛先型衝突要約のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_MergeCounts => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_MergeCounts", resourceCulture);

    /// <summary>宛先型衝突後に完了したマージ数のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_MergeSuccesses => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_MergeSuccesses", resourceCulture);

    /// <summary>マージ時の宛先型衝突理由のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_MergeReason => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_MergeReason", resourceCulture);

    /// <summary>マージ時の宛先型衝突案内のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_DestinationTypeConflict_MergeGuidance => ResourceManager.GetString("FileDbMutationReport_DestinationTypeConflict_MergeGuidance", resourceCulture);

    /// <summary>ファイル型名のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_File => ResourceManager.GetString("FileDbMutationReport_File", resourceCulture);

    /// <summary>フォルダー型名のローカライズ済み表示。</summary>
    public static string FileDbMutationReport_Directory => ResourceManager.GetString("FileDbMutationReport_Directory", resourceCulture);
    /// <summary>Localized portable settings startup notification.</summary>
    public static string PortableSettingsRecovered => ResourceManager.GetString("PortableSettingsRecovered", resourceCulture);

    /// <summary>Localized portable settings startup notification.</summary>
    public static string PortableSettingsStartupSaveFailed => ResourceManager.GetString("PortableSettingsStartupSaveFailed", resourceCulture);

    /// <summary>Localized portable settings startup notification.</summary>
    public static string PortableSettingsStartupFailed => ResourceManager.GetString("PortableSettingsStartupFailed", resourceCulture);

    /// <summary>Localized portable settings startup notification.</summary>
    public static string ApplicationAlreadyStarted => ResourceManager.GetString("ApplicationAlreadyStarted", resourceCulture);

    /// <summary>Localized settings persistence failure notification.</summary>
    public static string SettingsSaveFailed => ResourceManager.GetString("SettingsSaveFailed", resourceCulture);

    /// <summary>Localized settings persistence failure notification.</summary>
    public static string SettingsPartiallySaved => ResourceManager.GetString("SettingsPartiallySaved", resourceCulture);

    /// <summary>Localized settings persistence failure notification.</summary>
    public static string SettingsApplyIncomplete => ResourceManager.GetString("SettingsApplyIncomplete", resourceCulture);

    /// <summary>Localized settings persistence failure notification.</summary>
    public static string SettingsSaveFailedDuringShutdown => ResourceManager.GetString("SettingsSaveFailedDuringShutdown", resourceCulture);

    /// <summary>BMT の対象と失敗原因を示す通知書式です。</summary>
    public static string Beatoraja_bmt_output_failure_format => ResourceManager.GetString("Beatoraja_bmt_output_failure_format", resourceCulture);

    /// <summary>起動前の必須ディレクトリ検査失敗を示す通知書式です。</summary>
    public static string LibraryDirectoryPreflightEarlyWarningFormat => ResourceManager.GetString("LibraryDirectoryPreflightEarlyWarningFormat", resourceCulture);

    /// <summary>ライブラリ構築後または更新操作中の必須ディレクトリ再検査失敗を示す通知書式です。</summary>
    public static string LibraryDirectoryPreflightLateWarningFormat => ResourceManager.GetString("LibraryDirectoryPreflightLateWarningFormat", resourceCulture);

    /// <summary>進捗表示に使う必須ディレクトリ検査失敗の短い案内です。</summary>
    public static string LibraryDirectoryPreflightProgressFailure => ResourceManager.GetString("LibraryDirectoryPreflightProgressFailure", resourceCulture);

    /// <summary>BMS 検索フォルダーの用途名です。</summary>
    public static string LibraryDirectoryPreflightBmsRootRole => ResourceManager.GetString("LibraryDirectoryPreflightBmsRootRole", resourceCulture);

    /// <summary>LR2 出力フォルダーの既定用途名です。</summary>
    public static string LibraryDirectoryPreflightLr2OutputRole => ResourceManager.GetString("LibraryDirectoryPreflightLr2OutputRole", resourceCulture);

    /// <summary>LR2 通常出力フォルダーの用途名です。</summary>
    public static string LibraryDirectoryPreflightLr2NormalOutputRole => ResourceManager.GetString("LibraryDirectoryPreflightLr2NormalOutputRole", resourceCulture);

    /// <summary>LR2 追加出力フォルダーの用途名です。</summary>
    public static string LibraryDirectoryPreflightLr2AdditionalOutputRole => ResourceManager.GetString("LibraryDirectoryPreflightLr2AdditionalOutputRole", resourceCulture);

    /// <summary>LR2 ルート型出力フォルダーの用途名です。</summary>
    public static string LibraryDirectoryPreflightLr2RootOutputRole => ResourceManager.GetString("LibraryDirectoryPreflightLr2RootOutputRole", resourceCulture);

    /// <summary>未存在ディレクトリの原因名です。</summary>
    public static string LibraryDirectoryPreflightCauseNotFound => ResourceManager.GetString("LibraryDirectoryPreflightCauseNotFound", resourceCulture);

    /// <summary>アクセス拒否の原因名です。</summary>
    public static string LibraryDirectoryPreflightCauseAccessDenied => ResourceManager.GetString("LibraryDirectoryPreflightCauseAccessDenied", resourceCulture);

    /// <summary>ディレクトリではない場合の原因名です。</summary>
    public static string LibraryDirectoryPreflightCauseNotDirectory => ResourceManager.GetString("LibraryDirectoryPreflightCauseNotDirectory", resourceCulture);

    /// <summary>不正なパスの原因名です。</summary>
    public static string LibraryDirectoryPreflightCauseInvalidPath => ResourceManager.GetString("LibraryDirectoryPreflightCauseInvalidPath", resourceCulture);

    /// <summary>不正な設定の原因名です。</summary>
    public static string LibraryDirectoryPreflightCauseInvalidConfiguration => ResourceManager.GetString("LibraryDirectoryPreflightCauseInvalidConfiguration", resourceCulture);

    /// <summary>読み取り I/O 失敗の原因名です。</summary>
    public static string LibraryDirectoryPreflightCauseIo => ResourceManager.GetString("LibraryDirectoryPreflightCauseIo", resourceCulture);

    /// <summary>BMS 検索フォルダーを復旧する案内です。</summary>
    public static string LibraryDirectoryPreflightBmsGuidance => ResourceManager.GetString("LibraryDirectoryPreflightBmsGuidance", resourceCulture);

    /// <summary>LR2 出力フォルダーを復旧する案内です。</summary>
    public static string LibraryDirectoryPreflightLr2Guidance => ResourceManager.GetString("LibraryDirectoryPreflightLr2Guidance", resourceCulture);

    /// <summary>ファイルが見つからないか、config.xml / config.xmh ではありません。</summary>
    public static string Error_InvalidLR2ConfigFile => ResourceManager.GetString("Error_InvalidLR2ConfigFile", resourceCulture);

    /// <summary>LR2設定XMLの config セクションが見つかりません。</summary>
    public static string Error_LR2ConfigSectionMissing => ResourceManager.GetString("Error_LR2ConfigSectionMissing", resourceCulture);

    /// <summary>Shift_JISで表現できない文字がディレクトリパスに含まれています。</summary>
    public static string Error_DirectoryPathsNotShiftJisFormat => ResourceManager.GetString("Error_DirectoryPathsNotShiftJisFormat", resourceCulture);

    /// <summary>指定されたディレクトリの一部または全てが存在しません。</summary>
    public static string Error_BmsSearchDirectoriesMissing => ResourceManager.GetString("Error_BmsSearchDirectoriesMissing", resourceCulture);

    /// <summary>登録済みディレクトリまたはその親・子ディレクトリは追加できません。</summary>
    public static string Error_BmsSearchDirectoriesOverlap => ResourceManager.GetString("Error_BmsSearchDirectoriesOverlap", resourceCulture);

    /// <summary>値は0より大きい必要があります。</summary>
    public static string Error_PositiveValueRequired => ResourceManager.GetString("Error_PositiveValueRequired", resourceCulture);

    /// <summary>値は0以上である必要があります。</summary>
    public static string Error_NonNegativeValueRequired => ResourceManager.GetString("Error_NonNegativeValueRequired", resourceCulture);

    /// <summary>値は{0}以下である必要があります。</summary>
    public static string Error_ValueMustNotExceedFormat => ResourceManager.GetString("Error_ValueMustNotExceedFormat", resourceCulture);

    /// <summary>ファイルが見つからないか、song.db ではありません。</summary>
    public static string Error_InvalidLR2SongDbFile => ResourceManager.GetString("Error_InvalidLR2SongDbFile", resourceCulture);

    /// <summary>ファイルが見つからないか、拡張子が .db ではありません。</summary>
    public static string Error_InvalidLR2ScoreDbFile => ResourceManager.GetString("Error_InvalidLR2ScoreDbFile", resourceCulture);

    /// <summary>実行ファイルが見つからないか、{0} ではありません。</summary>
    public static string Error_InvalidPlayerExecutableFormat => ResourceManager.GetString("Error_InvalidPlayerExecutableFormat", resourceCulture);

    /// <summary>実行ファイルが見つかりません。</summary>
    public static string Error_ExecutableNotFound => ResourceManager.GetString("Error_ExecutableNotFound", resourceCulture);

    /// <summary>不正な bmson 入力を示すメッセージです。{0} は対象ファイルの実pathです。</summary>
    public static string Error_InvalidBmsonInputFormat => ResourceManager.GetString("Error_InvalidBmsonInputFormat", resourceCulture);

    /// <summary>BMS ファイルが見つかりません。</summary>
    public static string Error_BmsFileNotFound => ResourceManager.GetString("Error_BmsFileNotFound", resourceCulture);

    /// <summary>{0} ハッシュではありません。</summary>
    public static string Error_InvalidHashFormat => ResourceManager.GetString("Error_InvalidHashFormat", resourceCulture);

    /// <summary>{0} ハッシュではありません。値: {1}</summary>
    public static string Error_InvalidHashValueFormat => ResourceManager.GetString("Error_InvalidHashValueFormat", resourceCulture);

    /// <summary>出力先ディレクトリが指定されていません。</summary>
    public static string Error_OutputDirectoryNotSet => ResourceManager.GetString("Error_OutputDirectoryNotSet", resourceCulture);

    /// <summary>出力先ディレクトリが存在しません。</summary>
    public static string Error_OutputDirectoryNotFoundFormat => ResourceManager.GetString("Error_OutputDirectoryNotFoundFormat", resourceCulture);

    /// <summary>ルートディレクトリの名前は変更できません。</summary>
    public static string Error_CannotRenameRootDirectory => ResourceManager.GetString("Error_CannotRenameRootDirectory", resourceCulture);

    /// <summary>ENTRY LEVELの固定数値入力形式を案内します。</summary>
    public static string Error_PlaylistEntryLevelFormat => ResourceManager.GetString("Error_PlaylistEntryLevelFormat", resourceCulture);

    /// <summary>ヘッダーの解析に失敗しました。</summary>
    public static string Error_PlaylistHeaderParseFailed => ResourceManager.GetString("Error_PlaylistHeaderParseFailed", resourceCulture);

    /// <summary>データの解析に失敗しました。</summary>
    public static string Error_PlaylistDataParseFailed => ResourceManager.GetString("Error_PlaylistDataParseFailed", resourceCulture);

    /// <summary>{0}のメインウィンドウ待機がタイムアウトしました。</summary>
    public static string Error_PlayerMainWindowTimeoutFormat => ResourceManager.GetString("Error_PlayerMainWindowTimeoutFormat", resourceCulture);

    /// <summary>{0}の起動がタイムアウトしました。</summary>
    public static string Error_PlayerStartupTimeoutFormat => ResourceManager.GetString("Error_PlayerStartupTimeoutFormat", resourceCulture);

    /// <summary>{0}の起動に失敗しました。</summary>
    public static string Error_PlayerStartupFailedFormat => ResourceManager.GetString("Error_PlayerStartupFailedFormat", resourceCulture);

    /// <summary>{0}の操作対象ウィンドウへのフォーカス待機がタイムアウトしました。</summary>
    public static string Error_PlayerFocusTimeoutFormat => ResourceManager.GetString("Error_PlayerFocusTimeoutFormat", resourceCulture);

    /// <summary>{0}操作後の前面ウィンドウの復元がタイムアウトしました。</summary>
    public static string Error_PlayerForegroundRestoreAfterOperationTimeoutFormat => ResourceManager.GetString("Error_PlayerForegroundRestoreAfterOperationTimeoutFormat", resourceCulture);

    /// <summary>LR2のウィンドウスタイル適用がタイムアウトしました。</summary>
    public static string Error_LR2WindowStyleTimeout => ResourceManager.GetString("Error_LR2WindowStyleTimeout", resourceCulture);

    /// <summary>uBMplayを起動できませんでした。</summary>
    public static string Error_UbmplayStartupFailed => ResourceManager.GetString("Error_UbmplayStartupFailed", resourceCulture);

    /// <summary>uBMplayの再生要求の受付待機がタイムアウトしました。</summary>
    public static string Error_UbmplayPlaybackRequestTimeout => ResourceManager.GetString("Error_UbmplayPlaybackRequestTimeout", resourceCulture);

    /// <summary>uBMplayの譜面読込み待機がタイムアウトしました。</summary>
    public static string Error_UbmplayChartLoadTimeout => ResourceManager.GetString("Error_UbmplayChartLoadTimeout", resourceCulture);

    /// <summary>{0} を開く</summary>
    public static string Open_file_title_format => ResourceManager.GetString("Open_file_title_format", resourceCulture);

    /// <summary>すべてのファイル(*.*)|*.*</summary>
    public static string All_file_exts => ResourceManager.GetString("All_file_exts", resourceCulture);

    /// <summary>SQLファイル(*.sql)|*.sql</summary>
    public static string Sql_file_exts => ResourceManager.GetString("Sql_file_exts", resourceCulture);

    /// <summary>難易度表ファイルを開く</summary>
    public static string Open_PlaylistTable => ResourceManager.GetString("Open_PlaylistTable", resourceCulture);

    /// <summary>難易度表のJSON・HTMLをまとめて、または形式別に選択するフィルターです。</summary>
    public static string Playlist_table_file_exts => ResourceManager.GetString("Playlist_table_file_exts", resourceCulture);

    /// <summary>プレイリストデータを保存</summary>
    public static string Save_PlaylistBackup => ResourceManager.GetString("Save_PlaylistBackup", resourceCulture);

    /// <summary>プレイリストバックアップを開く</summary>
    public static string Open_PlaylistBackup => ResourceManager.GetString("Open_PlaylistBackup", resourceCulture);

    /// <summary>プレイリストをバックアップから復元します。</summary>
    public static string Confirm_RestorePlaylistBackup => ResourceManager.GetString("Confirm_RestorePlaylistBackup", resourceCulture);

    /// <summary>外部表の実本文量が上限を超えたことを通知します。</summary>
    public static string Error_ExternalPlaylistBodySizeLimitExceeded => ResourceManager.GetString("Error_ExternalPlaylistBodySizeLimitExceeded", resourceCulture);

    /// <summary>管理データ撤去後は成否にかかわらず終了することを確認します。</summary>
    public static string Confirm_UninstallApplicationData => ResourceManager.GetString("Confirm_UninstallApplicationData", resourceCulture);

    /// <summary>アプリケーションを終了します。</summary>
    public static string Msg_ApplicationWillExit => ResourceManager.GetString("Msg_ApplicationWillExit", resourceCulture);

    /// <summary>.NETでエラーが発生しました。</summary>
    public static string Error_UnhandledExceptionFormat => ResourceManager.GetString("Error_UnhandledExceptionFormat", resourceCulture);

    /// <summary>プレイリスト名・URI・出力先フォルダ名を確認してください。</summary>
    public static string Error_PlaylistPropertiesInvalid => ResourceManager.GetString("Error_PlaylistPropertiesInvalid", resourceCulture);

    /// <summary>譜面ビューア登録用のコピーの処理済み件数と対象件数を表示します。</summary>
    public static string Statusbar_progress_score_viewer_registration_copy_format => ResourceManager.GetString("Statusbar_progress_score_viewer_registration_copy_format", resourceCulture);

    /// <summary>譜面ビューアの登録状況の照会の処理済み件数と対象件数を表示します。</summary>
    public static string Statusbar_progress_score_viewer_registration_query_format => ResourceManager.GetString("Statusbar_progress_score_viewer_registration_query_format", resourceCulture);

    /// <summary>譜面ビューアへの送信の処理済み件数と対象件数を表示します。</summary>
    public static string Statusbar_progress_score_viewer_registration_upload_format => ResourceManager.GetString("Statusbar_progress_score_viewer_registration_upload_format", resourceCulture);

    /// <summary>メンテナンスツリーに表示する未登録譜面の項目名です。</summary>
    public static string ScoreViewerUnregisteredCharts => ResourceManager.GetString("ScoreViewerUnregisteredCharts", resourceCulture);

    /// <summary>表示中の候補を一括登録するボタン名です。</summary>
    public static string RegisterDisplayedScoreViewerCharts => ResourceManager.GetString("RegisterDisplayedScoreViewerCharts", resourceCulture);

    /// <summary>譜面ビューアの初回準備中に表示する案内です。</summary>
    public static string ScoreViewerCatalogueLoading => ResourceManager.GetString("ScoreViewerCatalogueLoading", resourceCulture);

    /// <summary>未登録一覧の準備失敗と再試行の方法を知らせる文言です。</summary>
    public static string Error_ScoreViewerCataloguePreparation => ResourceManager.GetString("Error_ScoreViewerCataloguePreparation", resourceCulture);

    /// <summary>表示譜面の登録前に、照会する候補件数を示す確認文です。</summary>
    public static string Msg_RegisterDisplayedScoreViewerCandidates => ResourceManager.GetString("Msg_RegisterDisplayedScoreViewerCandidates", resourceCulture);

    /// <summary>譜面ビューア登録の永続除外を読み込めないか保存できないときの通知です。</summary>
    public static string Warn_ScoreViewerExclusionStorage => ResourceManager.GetString("Warn_ScoreViewerExclusionStorage", resourceCulture);

    /// <summary>譜面ビューア登録の別の操作を受付できないことを表示します。</summary>
    public static string Warn_ScoreViewerRegistrationBusy => ResourceManager.GetString("Warn_ScoreViewerRegistrationBusy", resourceCulture);

    /// <summary>登録先が対応できない譜面の合計件数を表示します。</summary>
    public static string Warn_ScoreViewerRegistrationUnsupportedFormat => ResourceManager.GetString("Warn_ScoreViewerRegistrationUnsupportedFormat", resourceCulture);

    /// <summary>ファイルサイズが上限を超えた譜面の件数を表示します。</summary>
    public static string Warn_ScoreViewerRegistrationFileTooLargeFormat => ResourceManager.GetString("Warn_ScoreViewerRegistrationFileTooLargeFormat", resourceCulture);

    /// <summary>登録先がBMSとして認識できなかった譜面の件数を表示します。</summary>
    public static string Warn_ScoreViewerRegistrationInvalidBmsFormat => ResourceManager.GetString("Warn_ScoreViewerRegistrationInvalidBmsFormat", resourceCulture);

    /// <summary>処理に失敗した件数を示し、ログの確認を案内します。</summary>
    public static string Warn_ScoreViewerRegistrationProcessingFailureFormat => ResourceManager.GetString("Warn_ScoreViewerRegistrationProcessingFailureFormat", resourceCulture);

    /// <summary>譜面ビューアへの登録処理に失敗しました。</summary>
    public static string Error_ScoreViewerRegistrationFailedFormat => ResourceManager.GetString("Error_ScoreViewerRegistrationFailedFormat", resourceCulture);

    /// <summary>再生/一時停止</summary>
    public static string Tooltip_play_pause => ResourceManager.GetString("Tooltip_play_pause", resourceCulture);

    /// <summary>停止</summary>
    public static string Tooltip_stop => ResourceManager.GetString("Tooltip_stop", resourceCulture);

    /// <summary>前の曲</summary>
    public static string Tooltip_previous_track => ResourceManager.GetString("Tooltip_previous_track", resourceCulture);

    /// <summary>次の曲</summary>
    public static string Tooltip_next_track => ResourceManager.GetString("Tooltip_next_track", resourceCulture);

    /// <summary>プレイヤーパネルの開閉</summary>
    public static string Tooltip_toggle_player_panel => ResourceManager.GetString("Tooltip_toggle_player_panel", resourceCulture);

    /// <summary>プレイヤー設定</summary>
    public static string Tooltip_player_settings => ResourceManager.GetString("Tooltip_player_settings", resourceCulture);

    /// <summary>発狂BMS難度推定表 EASY</summary>
    public static string Insane_estimation_table_easy => ResourceManager.GetString("Insane_estimation_table_easy", resourceCulture);

    /// <summary>発狂BMS難度推定表 NORMAL</summary>
    public static string Insane_estimation_table_normal => ResourceManager.GetString("Insane_estimation_table_normal", resourceCulture);

    /// <summary>発狂BMS難度推定表 HARD</summary>
    public static string Insane_estimation_table_hard => ResourceManager.GetString("Insane_estimation_table_hard", resourceCulture);

    /// <summary>発狂BMS難度推定表 FC</summary>
    public static string Insane_estimation_table_fc => ResourceManager.GetString("Insane_estimation_table_fc", resourceCulture);

    public static string Label_CustomFolderOutputBase => ResourceManager.GetString("Label_CustomFolderOutputBase", resourceCulture);

    /// <summary>現在の導入先を出力へ取り込む変更を拒否し、別の確定ルートへの変更を案内します。</summary>
    public static string Validation_OutputBaseContainsInstallDirectoryFormat => ResourceManager.GetString("Validation_OutputBaseContainsInstallDirectoryFormat", resourceCulture);

    public static string Validation_OutputBasesOverlapFormat => ResourceManager.GetString("Validation_OutputBasesOverlapFormat", resourceCulture);

    public static string Validation_OutputBaseInsideBmsRootFormat => ResourceManager.GetString("Validation_OutputBaseInsideBmsRootFormat", resourceCulture);

    public static string Confirm_CustomFolderOutputSearchRootsRemovedFormat => ResourceManager.GetString("Confirm_CustomFolderOutputSearchRootsRemovedFormat", resourceCulture);

    public static string Confirm_CustomFolderOutputChangesFormat => ResourceManager.GetString("Confirm_CustomFolderOutputChangesFormat", resourceCulture);

    /// <summary>必要な音源の読込み失敗と対象・処理段階の表示書式を取得します。</summary>
    public static string AudioRequiredResourceLoadFailureFormat => ResourceManager.GetString("AudioRequiredResourceLoadFailureFormat", resourceCulture);

    /// <summary>音声出力失敗と処理段階の表示書式を取得します。</summary>
    public static string AudioCallbackOutputFailureFormat => ResourceManager.GetString("AudioCallbackOutputFailureFormat", resourceCulture);

    /// <summary>native解放を確認できなかったことを示します。</summary>
    public static string AudioDeviceTestCleanupFailure => ResourceManager.GetString("AudioDeviceTestCleanupFailure", resourceCulture);

    /// <summary>正の無限大のSTOPを現在のBPMで停止時間へ変換できない理由を取得します。</summary>
    public static string BmsInfiniteStopTimingFailure => ResourceManager.GetString("BmsInfiniteStopTimingFailure", resourceCulture);

    /// <summary>正の無限大の小節長から譜面時刻を計算できない理由を取得します。</summary>
    public static string BmsInfiniteMeasureLengthTimingFailure => ResourceManager.GetString("BmsInfiniteMeasureLengthTimingFailure", resourceCulture);

    /// <summary>保留パッケージの導入操作を案内するローカライズ済み文言を取得します。</summary>
    public static string InstallDestination_SelectCandidate => ResourceManager.GetString("InstallDestination_SelectCandidate", resourceCulture);

    /// <summary>保留パッケージの導入操作を案内するローカライズ済み文言を取得します。</summary>
    public static string Details_show_diag_new_install => ResourceManager.GetString("Details_show_diag_new_install", resourceCulture);

    /// <summary>保留パッケージの導入操作を案内するローカライズ済み文言を取得します。</summary>
    public static string Confirm_NewPackageInstall => ResourceManager.GetString("Confirm_NewPackageInstall", resourceCulture);

    /// <summary>スコアDBが設定されていません。設定の「プレイヤー連携」で取得元を選んでください。beatorajaを使う場合は同じページでプレイヤーを選び、LR2を使う場合は「一般」で動作モードを「LR2 連携」にしてください。</summary>
    public static string Error_RecommendationScoreNotConfigured => ResourceManager.GetString("Error_RecommendationScoreNotConfigured", resourceCulture);

    /// <summary>選択中のスコアDBを読み込めませんでした。</summary>
    public static string Error_RecommendationScoreReadFailed => ResourceManager.GetString("Error_RecommendationScoreReadFailed", resourceCulture);

    /// <summary>モデルに一致するプレイ記録がありません。</summary>
    public static string Error_RecommendationNoObservations => ResourceManager.GetString("Error_RecommendationNoObservations", resourceCulture);

    /// <summary>プレイ記録から実力を推定できませんでした。</summary>
    public static string Error_RecommendationRatingFailed => ResourceManager.GetString("Error_RecommendationRatingFailed", resourceCulture);

    /// <summary>LR2カスタムフォルダの変更確認の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_phase_lr2_folder_file_check => ResourceManager.GetString("Statusbar_progress_phase_lr2_folder_file_check", resourceCulture);

    /// <summary>外部プレイリストの同期の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_external_playlist_sync => ResourceManager.GetString("Statusbar_progress_task_external_playlist_sync", resourceCulture);

    /// <summary>選択プレイリストの再同期の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_playlist_manual_reload => ResourceManager.GetString("Statusbar_progress_task_playlist_manual_reload", resourceCulture);

    /// <summary>難易度表リストの取得の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_external_table_catalog => ResourceManager.GetString("Statusbar_progress_task_external_table_catalog", resourceCulture);

    /// <summary>プレイリスト索引の準備の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_playlist_index => ResourceManager.GetString("Statusbar_progress_task_playlist_index", resourceCulture);

    /// <summary>譜面一覧の索引・ソートキャッシュの準備の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_chart_list_preparation => ResourceManager.GetString("Statusbar_progress_task_chart_list_preparation", resourceCulture);

    /// <summary>プレイリストURLの補完の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_playlist_url_completion => ResourceManager.GetString("Statusbar_progress_task_playlist_url_completion", resourceCulture);

    /// <summary>フォルダ一覧の更新の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_folder_tree => ResourceManager.GetString("Statusbar_progress_task_folder_tree", resourceCulture);

    /// <summary>LR2カスタムフォルダ出力の修復の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_custom_folder_repair => ResourceManager.GetString("Statusbar_progress_task_custom_folder_repair", resourceCulture);

    /// <summary>BMTの出力の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_bmt_output => ResourceManager.GetString("Statusbar_progress_task_bmt_output", resourceCulture);

    /// <summary>起動後のメモリ整理の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_gc => ResourceManager.GetString("Statusbar_progress_task_gc", resourceCulture);

    /// <summary>LR2楽曲DB同期の準備の進捗行を識別する文言を取得します。</summary>
    public static string Statusbar_progress_task_lr2_sync_enrollment => ResourceManager.GetString("Statusbar_progress_task_lr2_sync_enrollment", resourceCulture);

    /// <summary>起動に伴う追加処理の親行名を取得します。</summary>
    public static string Statusbar_progress_startup_additional => ResourceManager.GetString("Statusbar_progress_startup_additional", resourceCulture);

    /// <summary>操作名に完了状態を添える表示書式を取得します。</summary>
    public static string Statusbar_progress_operation_completed_format => ResourceManager.GetString("Statusbar_progress_operation_completed_format", resourceCulture);

    /// <summary>操作名に失敗状態を添える表示書式を取得します。</summary>
    public static string Statusbar_progress_operation_failed_format => ResourceManager.GetString("Statusbar_progress_operation_failed_format", resourceCulture);

    /// <summary>プレイリストのプロパティ更新を表す進捗行名を取得します。</summary>
    public static string Statusbar_progress_task_playlist_property_update => ResourceManager.GetString("Statusbar_progress_task_playlist_property_update", resourceCulture);

    /// <summary>フォルダ名の自動変更を表す進捗行名を取得します。</summary>
    public static string Statusbar_progress_task_folder_rename => ResourceManager.GetString("Statusbar_progress_task_folder_rename", resourceCulture);

    /// <summary>重複ファイルチェックのフォルダ統合・重複削除の実行中を表す進捗行名を取得します。</summary>
    public static string Statusbar_progress_task_duplicate_maintenance => ResourceManager.GetString("Statusbar_progress_task_duplicate_maintenance", resourceCulture);

    /// <summary>サマリーから実行するプレイリスト外部プロパティ初期化の進捗名です。</summary>
    public static string Statusbar_progress_task_playlist_external_property_initialization => ResourceManager.GetString("Statusbar_progress_task_playlist_external_property_initialization", resourceCulture);

    /// <summary>準備済み譜面対象の所持識別・形式・配置が一致せず、変更を実行しなかった原因を示します。</summary>
    public static string Error_PreparedChartTargetMismatch => ResourceManager.GetString("Error_PreparedChartTargetMismatch", resourceCulture);
    public static string WarningDigest_InstallEstimationAudioMissing => ResourceManager.GetString("WarningDigest_InstallEstimationAudioMissing", resourceCulture);

    public static string WarningDigest_InstallEstimationAudioUnverifiable => ResourceManager.GetString("WarningDigest_InstallEstimationAudioUnverifiable", resourceCulture);

    public static string Warning_InstallEstimationAudioMissing => ResourceManager.GetString("Warning_InstallEstimationAudioMissing", resourceCulture);

    public static string Warning_InstallEstimationAudioUnverifiable => ResourceManager.GetString("Warning_InstallEstimationAudioUnverifiable", resourceCulture);

    public static string ChartPropertiesVerificationBasis => ResourceManager.GetString("ChartPropertiesVerificationBasis", resourceCulture);

    public static string ChartPropertiesVerificationPath => ResourceManager.GetString("ChartPropertiesVerificationPath", resourceCulture);

    public static string ChartPropertiesConfiguredDestination => ResourceManager.GetString("ChartPropertiesConfiguredDestination", resourceCulture);

    public static string ChartPropertiesFirstCandidate => ResourceManager.GetString("ChartPropertiesFirstCandidate", resourceCulture);

    public static string ChartPropertiesCurrentPlacement => ResourceManager.GetString("ChartPropertiesCurrentPlacement", resourceCulture);

    public static string ChartPropertiesUnverifiable => ResourceManager.GetString("ChartPropertiesUnverifiable", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_title => ResourceManager.GetString("Playlist_import_title", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_external => ResourceManager.GetString("Playlist_import_external", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_builtin => ResourceManager.GetString("Playlist_import_builtin", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_url_file => ResourceManager.GetString("Playlist_import_url_file", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_search => ResourceManager.GetString("Playlist_import_search", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_hide_urls => ResourceManager.GetString("Playlist_import_hide_urls", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_hide_names => ResourceManager.GetString("Playlist_import_hide_names", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_select_matching => ResourceManager.GetString("Playlist_import_select_matching", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_selected => ResourceManager.GetString("Playlist_import_selected", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_remove => ResourceManager.GetString("Playlist_import_remove", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_clear => ResourceManager.GetString("Playlist_import_clear", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_add => ResourceManager.GetString("Playlist_import_add", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_start => ResourceManager.GetString("Playlist_import_start", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_counts_format => ResourceManager.GetString("Playlist_import_counts_format", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_catalog_not_started => ResourceManager.GetString("Playlist_import_catalog_not_started", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_catalog_loading => ResourceManager.GetString("Playlist_import_catalog_loading", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_catalog_failed => ResourceManager.GetString("Playlist_import_catalog_failed", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_catalog_empty => ResourceManager.GetString("Playlist_import_catalog_empty", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_input_empty => ResourceManager.GetString("Playlist_import_input_empty", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_busy => ResourceManager.GetString("Playlist_import_busy", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_not_ready => ResourceManager.GetString("Playlist_import_not_ready", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_shutting_down => ResourceManager.GetString("Playlist_import_shutting_down", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_no_targets_format => ResourceManager.GetString("Playlist_import_no_targets_format", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_registered_url => ResourceManager.GetString("Playlist_import_registered_url", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_same_name => ResourceManager.GetString("Playlist_import_same_name", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_estimation_group => ResourceManager.GetString("Playlist_import_estimation_group", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_recommendation_group => ResourceManager.GetString("Playlist_import_recommendation_group", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_input_description => ResourceManager.GetString("Playlist_import_input_description", resourceCulture);

    /// <summary>プレイリストインポート画面の表示文言です。</summary>
    public static string Playlist_import_result_skipped_url_header => ResourceManager.GetString("Playlist_import_result_skipped_url_header", resourceCulture);
    /// <summary>音声デバイス一覧の取得中に表示する状態文を取得します。</summary>
    public static string AudioDeviceListLoading => ResourceManager.GetString("AudioDeviceListLoading", resourceCulture);

    /// <summary>音声デバイス一覧の更新失敗時に表示する状態文を取得します。</summary>
    public static string AudioDeviceListRefreshFailed => ResourceManager.GetString("AudioDeviceListRefreshFailed", resourceCulture);

    /// <summary>LR2バックアップの保存後に最適化を完了できなかった場合の警告を取得します。</summary>
    public static string Warn_LR2BackupOptimizationIncomplete => ResourceManager.GetString("Warn_LR2BackupOptimizationIncomplete", resourceCulture);

    /// <summary>コピーを拒否したフォルダリンクのパスを示す書式を取得します。</summary>
    public static string Error_DirectoryLinkCopyNotAllowedFormat => ResourceManager.GetString("Error_DirectoryLinkCopyNotAllowedFormat", resourceCulture);

    /// <summary>専用バックアップ保存先と世代整理の削除範囲の説明を取得します。</summary>
    public static string Backup_destination_description => ResourceManager.GetString("Backup_destination_description", resourceCulture);

    /// <summary>設定の局所操作に使う表示文言を取得します。</summary>
    public static string Settings_confirm_bms_roots => ResourceManager.GetString("Settings_confirm_bms_roots", resourceCulture);
    /// <summary>設定の局所操作に使う表示文言を取得します。</summary>
    public static string Settings_confirm_bmt => ResourceManager.GetString("Settings_confirm_bmt", resourceCulture);
    /// <summary>設定の局所操作に使う表示文言を取得します。</summary>
    public static string Settings_confirm_environment => ResourceManager.GetString("Settings_confirm_environment", resourceCulture);
    /// <summary>設定の局所操作に使う表示文言を取得します。</summary>
    public static string Settings_start_environment => ResourceManager.GetString("Settings_start_environment", resourceCulture);
    /// <summary>設定の局所操作に使う表示文言を取得します。</summary>
    public static string Settings_cancel_changes => ResourceManager.GetString("Settings_cancel_changes", resourceCulture);
    /// <summary>設定の局所操作に使う表示文言を取得します。</summary>
    public static string Settings_replacement_install => ResourceManager.GetString("Settings_replacement_install", resourceCulture);
    /// <summary>BMS検索対象から削除する現在のインストール先の見出しを取得します。</summary>
    public static string Settings_removed_install => ResourceManager.GetString("Settings_removed_install", resourceCulture);
    /// <summary>現在のインストール先を削除するときに、残った候補から変更先を選ぶ案内を取得します。</summary>
    public static string Settings_replacement_install_required => ResourceManager.GetString("Settings_replacement_install_required", resourceCulture);
    /// <summary>変更先候補がなく、検索対象の追加または削除操作の取消を求める案内を取得します。</summary>
    public static string Settings_replacement_install_empty => ResourceManager.GetString("Settings_replacement_install_empty", resourceCulture);
    /// <summary>設定画面の下部で不備の一覧を示す案内欄の見出しです。</summary>
    public static string Settings_deficiency_guidance_title => ResourceManager.GetString("Settings_deficiency_guidance_title", resourceCulture);
    /// <summary>不備のあるページ一覧の項目に付ける印の、支援技術向けの状態名です。</summary>
    public static string Settings_deficiency_page_mark => ResourceManager.GetString("Settings_deficiency_page_mark", resourceCulture);
    /// <summary>一覧の変更の未確定を示す案内です。</summary>
    public static string Settings_bms_candidate_unconfirmed => ResourceManager.GetString("Settings_bms_candidate_unconfirmed", resourceCulture);
    /// <summary>LR2ディレクトリが未解決でBMSディレクトリ欄が無効な間の案内です。</summary>
    public static string Settings_bms_editor_requires_lr2_root => ResourceManager.GetString("Settings_bms_editor_requires_lr2_root", resourceCulture);
    /// <summary>8.3短縮名を含む確定BMSディレクトリの警告の書式です。{0} は保存されている表記です。対応は必須ではありません。</summary>
    public static string Settings_bms_root_short_name_warning_format => ResourceManager.GetString("Settings_bms_root_short_name_warning_format", resourceCulture);
    /// <summary>新規インストール先の欄の見出しです。</summary>
    public static string Settings_new_install_section => ResourceManager.GetString("Settings_new_install_section", resourceCulture);
    /// <summary>新規インストール先の欄の説明です。</summary>
    public static string Settings_new_install_description => ResourceManager.GetString("Settings_new_install_description", resourceCulture);
    /// <summary>新規インストール先が未選択の理由です。</summary>
    public static string Error_InstallDirNotSelected => ResourceManager.GetString("Error_InstallDirNotSelected", resourceCulture);
    /// <summary>新規インストール先が登録済みのBMSディレクトリにない理由です。</summary>
    public static string Error_InvalidBmsInstallDirNotRegistered => ResourceManager.GetString("Error_InvalidBmsInstallDirNotRegistered", resourceCulture);
    /// <summary>LR2ディレクトリが未設定でLR2環境が使えない理由です。</summary>
    public static string Error_Lr2RootPathNotSet => ResourceManager.GetString("Error_Lr2RootPathNotSet", resourceCulture);
    /// <summary>BMSディレクトリが一件もない場合の理由です。</summary>
    public static string Error_BmsDirectoryAndInstallRequired => ResourceManager.GetString("Error_BmsDirectoryAndInstallRequired", resourceCulture);
    /// <summary>LR2設定を解決できない間の出力先の案内と、出力先確定の拒否理由です。</summary>
    public static string Settings_output_requires_lr2_root => ResourceManager.GetString("Settings_output_requires_lr2_root", resourceCulture);
    /// <summary>初回設定の下部で、不備が残っている間の開始の案内です。</summary>
    public static string Settings_start_requires_settings => ResourceManager.GetString("Settings_start_requires_settings", resourceCulture);
    /// <summary>初回設定の下部で、不備が解消された後の開始の案内です。</summary>
    public static string Settings_start_ready => ResourceManager.GetString("Settings_start_ready", resourceCulture);
    /// <summary>選択recordだけを確定する操作名です。</summary>
    public static string Settings_confirm_record => ResourceManager.GetString("Settings_confirm_record", resourceCulture);
    /// <summary>設定画面の環境とBMS編集の操作名です。</summary>
    public static string Settings_environment => ResourceManager.GetString("Settings_environment", resourceCulture);
    /// <summary>設定画面の環境とBMS編集の操作名です。</summary>
    public static string Settings_open_bms_roots => ResourceManager.GetString("Settings_open_bms_roots", resourceCulture);
    /// <summary>未完了の設定保存・処理を明示的に再試行する文言です。</summary>
    public static string Settings_retry => ResourceManager.GetString(nameof(Settings_retry), resourceCulture);
    /// <summary>採用済みの通常設定を保存できなかった場合に、主画面と設定画面で表示する案内です。</summary>
    public static string SettingsSaveFailure => ResourceManager.GetString(nameof(SettingsSaveFailure), resourceCulture);
    /// <summary>通常設定を保存できなかった場合に、終了前の再試行・破棄・取消を確認する文言です。</summary>
    public static string SettingsExitUnsaved => ResourceManager.GetString(nameof(SettingsExitUnsaved), resourceCulture);
    /// <summary>JSON出力の保存先と結果の表示文言です。</summary>
    public static string Playlist_json_export_title => ResourceManager.GetString("Playlist_json_export_title", resourceCulture);

    /// <summary>JSON出力の保存先と結果の表示文言です。</summary>
    public static string Playlist_json_export_paths_required => ResourceManager.GetString("Playlist_json_export_paths_required", resourceCulture);

    /// <summary>JSON出力の保存先と結果の表示文言です。</summary>
    public static string Playlist_json_export_paths_same => ResourceManager.GetString("Playlist_json_export_paths_same", resourceCulture);

    /// <summary>JSON出力の保存先と結果の表示文言です。</summary>
    public static string Playlist_json_export_path_invalid => ResourceManager.GetString("Playlist_json_export_path_invalid", resourceCulture);

    /// <summary>JSON出力の保存先と結果の表示文言です。</summary>
    public static string Playlist_json_export_partial_failure => ResourceManager.GetString("Playlist_json_export_partial_failure", resourceCulture);

    /// <summary>管理表の同一・包含出力を拒否する案内です。</summary>
    public static string Error_ManagedPlaylistOutputOverlap => ResourceManager.GetString(nameof(Error_ManagedPlaylistOutputOverlap), resourceCulture);
    /// <summary>出力先が他の表と重なる表を出力対象外にしたことを案内する導入文です。表名と出力先の一覧が続きます。</summary>
    public static string Warn_PlaylistOutputOverlapStopped => ResourceManager.GetString(nameof(Warn_PlaylistOutputOverlapStopped), resourceCulture);
    /// <summary>競合する未確定編集を破棄して別操作へ切り替える確認です。</summary>
    public static string Settings_confirm_discard_conflicting_candidates => ResourceManager.GetString(nameof(Settings_confirm_discard_conflicting_candidates), resourceCulture);
    /// <summary>未確定編集の破棄確認に示すLR2詳細パスの範囲名です。</summary>
    public static string Settings_lr2_detailed_paths => ResourceManager.GetString(nameof(Settings_lr2_detailed_paths), resourceCulture);
    /// <summary>終了時の未確定候補の破棄を既存確認へ併記する案内です。</summary>
    public static string Settings_candidates_discarded_on_exit => ResourceManager.GetString(nameof(Settings_candidates_discarded_on_exit), resourceCulture);
    /// <summary>BMT設定の保存後にURL切替が失敗し、旧URL残存の可能性と失敗後の追加整理を行わなかったことを伝えます。</summary>
    public static string Settings_bmt_url_switch_failed => ResourceManager.GetString(nameof(Settings_bmt_url_switch_failed), resourceCulture);
    /// <summary>設定採用後のBMT部分失敗を、URL残存と物理ファイル残存で区別する案内です。</summary>
    public static string Settings_bmt_files_remain => ResourceManager.GetString(nameof(Settings_bmt_files_remain), resourceCulture);
    public static string Confirm_DeleteRegisteredBmsRoots => ResourceManager.GetString("Confirm_DeleteRegisteredBmsRoots", resourceCulture);
    public static string Warn_CannotDeleteProtectedBmsRoot => ResourceManager.GetString("Warn_CannotDeleteProtectedBmsRoot", resourceCulture);
    public static string LibraryChartRemovalReport_RegistrationFailed => ResourceManager.GetString("LibraryChartRemovalReport_RegistrationFailed", resourceCulture);

    /// <summary>表再取得の処理済み件数の書式を取得します。</summary>
    public static string Playlist_reload_processed_label_format => ResourceManager.GetString("Playlist_reload_processed_label_format", resourceCulture);

    /// <summary>直近に試行を終了した表の補足書式を取得します。</summary>
    public static string Playlist_reload_last_processed_label_format => ResourceManager.GetString("Playlist_reload_last_processed_label_format", resourceCulture);
    /// <summary>保留復元失敗の選択画面に使う題名です。</summary>
    public static string PendingRestoreTitle => ResourceManager.GetString("PendingRestoreTitle", resourceCulture);

    /// <summary>保留復元失敗の選択画面に使う案内です。</summary>
    public static string PendingRestoreMessage => ResourceManager.GetString("PendingRestoreMessage", resourceCulture);

    /// <summary>保留復元失敗の選択画面に使う全登録消去とファイル保持の説明です。</summary>
    public static string PendingRestoreResetWarning => ResourceManager.GetString("PendingRestoreResetWarning", resourceCulture);

    /// <summary>保留復元失敗の選択画面に使う再試行ボタンです。</summary>
    public static string PendingRestoreRetry => ResourceManager.GetString("PendingRestoreRetry", resourceCulture);

    /// <summary>保留復元失敗の選択画面に使う一覧初期化ボタンです。</summary>
    public static string PendingRestoreReset => ResourceManager.GetString("PendingRestoreReset", resourceCulture);

    /// <summary>保留復元失敗の選択画面に使う終了ボタンです。</summary>
    public static string PendingRestoreExit => ResourceManager.GetString("PendingRestoreExit", resourceCulture);

    /// <summary>保留パッケージの不完全な列挙と対象pathを示す書式です。</summary>
    public static string Error_PendingDiscoveryIncompleteFormat => ResourceManager.GetString("Error_PendingDiscoveryIncompleteFormat", resourceCulture);

    /// <summary>読み取れない保留譜面のpathを示す書式です。</summary>
    public static string Error_PendingChartUnreadableFormat => ResourceManager.GetString("Error_PendingChartUnreadableFormat", resourceCulture);

    /// <summary>保留譜面の列挙失敗をpathと既存診断理由付きで示す書式です。</summary>
    public static string Error_PendingChartEnumerationFailedFormat => ResourceManager.GetString("Error_PendingChartEnumerationFailedFormat", resourceCulture);

    /// <summary>元原因を保持する保留復元の未確定失敗を示す文言です。</summary>
    public static string Error_PendingRestoreUncommitted => ResourceManager.GetString("Error_PendingRestoreUncommitted", resourceCulture);

    /// <summary>保留復元確認の表示失敗を、既存の表示状態付きで示す書式です。</summary>
    public static string Error_PendingRestoreDialogFailedFormat => ResourceManager.GetString("Error_PendingRestoreDialogFailedFormat", resourceCulture);

    /// <summary>保留復元確認から不明な選択が返った場合の説明です。</summary>
    public static string Error_PendingRestoreChoiceUnknown => ResourceManager.GetString("Error_PendingRestoreChoiceUnknown", resourceCulture);




    /// <summary>リソース定義の問題の理由を表示します。</summary>
    public static string ChartPropertiesExcludedEmpty => ResourceManager.GetString("ChartPropertiesExcludedEmpty", resourceCulture);

    /// <summary>リソース定義の問題の理由を表示します。</summary>
    public static string ChartPropertiesExcludedFileName => ResourceManager.GetString("ChartPropertiesExcludedFileName", resourceCulture);

    /// <summary>リソース定義の問題の理由を表示します。</summary>
    public static string ChartPropertiesExcludedKind => ResourceManager.GetString("ChartPropertiesExcludedKind", resourceCulture);

    /// <summary>リソース定義の問題の理由を表示します。</summary>
    public static string ChartPropertiesExcludedSyntax => ResourceManager.GetString("ChartPropertiesExcludedSyntax", resourceCulture);



    /// <summary>採用本文とは別のCP932問題原文と、その通常解釈との併記を明示します。</summary>
    public static string ChartPropertiesCp932AlternativeInterpretation => ResourceManager.GetString("ChartPropertiesCp932AlternativeInterpretation", resourceCulture);
    /// <summary>設定受理時に組込み予約領域へのBMS登録・出力基点を拒否する理由の書式です。{0}は用途、{1}は指定先、{2}は組込みフォルダで、設定訂正を案内します。</summary>
    public static string Validation_Lr2BuiltinCustomFolderReservedFormat => ResourceManager.GetString("Validation_Lr2BuiltinCustomFolderReservedFormat", resourceCulture);
    /// <summary>消失した明示導入先の再選択を案内します。</summary>
    public static string Error_InstallDestinationMissing => ResourceManager.GetString("Error_InstallDestinationMissing", resourceCulture);
    /// <summary>同じアプリでDB接続の終了失敗が発生し、正常終了を確認できないことを通知します。</summary>
    public static string DatabaseConnectionCloseFailed => ResourceManager.GetString("DatabaseConnectionCloseFailed", resourceCulture);
    /// <summary>追加出力先の追加で拒否したフォルダの一覧に付ける見出しです。</summary>
    public static string Error_AdditionalOutputBaseRejectedHeading => ResourceManager.GetString("Error_AdditionalOutputBaseRejectedHeading", resourceCulture);
    /// <summary>右クリック設定で「Webページを開く」の一覧を既定値へ戻す前の確認文です。</summary>
    public static string Confirm_RightClickRestoreWebDefaults => ResourceManager.GetString("Confirm_RightClickRestoreWebDefaults", resourceCulture);
    /// <summary>右クリック設定で「プログラムから開く」の一覧を既定値へ戻す前の確認文です。</summary>
    public static string Confirm_RightClickRestoreProgramDefaults => ResourceManager.GetString("Confirm_RightClickRestoreProgramDefaults", resourceCulture);
    /// <summary>右クリック設定で読み取れない保存値を両方の一覧の既定値で置き換える前の確認文です。</summary>
    public static string Confirm_RightClickRestoreInvalidDefaults => ResourceManager.GetString("Confirm_RightClickRestoreInvalidDefaults", resourceCulture);
    /// <summary>右クリック項目の削除を保存する前の確認の書式です。{0}は項目名です。</summary>
    public static string Confirm_RightClickDeleteActionFormat => ResourceManager.GetString("Confirm_RightClickDeleteActionFormat", resourceCulture);
    /// <summary>名前が空白だけの右クリック項目の削除を保存する前の確認文です。</summary>
    public static string Confirm_RightClickDeleteActionUnnamed => ResourceManager.GetString("Confirm_RightClickDeleteActionUnnamed", resourceCulture);
    /// <summary>プレイログ FOLDER 表示プリセットの削除を保存する前の確認の書式です。{0}はプリセット名です。</summary>
    public static string Confirm_RemovePlayHistoryFolderDisplayPresetFormat => ResourceManager.GetString("Confirm_RemovePlayHistoryFolderDisplayPresetFormat", resourceCulture);
    /// <summary>重複ツリーの先頭に置く、統合候補一覧のノードの見出しです。</summary>
    public static string Duplicate_merge_candidate_list => ResourceManager.GetString("Duplicate_merge_candidate_list", resourceCulture);
    /// <summary>統合候補一覧のSTATUS列で、安全性を確認していないグループに表示する文言です。</summary>
    public static string Duplicate_merge_candidate_status_unverified => ResourceManager.GetString("Duplicate_merge_candidate_status_unverified", resourceCulture);
    /// <summary>統合候補一覧のツールバーで、表示中のグループをすべて選択するボタンの文言です。</summary>
    public static string Duplicate_merge_candidate_select_visible => ResourceManager.GetString("Duplicate_merge_candidate_select_visible", resourceCulture);
    /// <summary>統合候補一覧のツールバーで、表示中のグループの選択をすべて解除するボタンの文言です。</summary>
    public static string Duplicate_merge_candidate_clear_visible => ResourceManager.GetString("Duplicate_merge_candidate_clear_visible", resourceCulture);
    /// <summary>統合候補一覧のツールバーで、優先統合先のウィンドウを開くボタンの文言です。</summary>
    public static string Duplicate_merge_candidate_preferred_destinations => ResourceManager.GetString("Duplicate_merge_candidate_preferred_destinations", resourceCulture);
    /// <summary>統合候補一覧の右クリックメニューで、選択行のグループのSELECTをオンにする項目の文言です。</summary>
    public static string Duplicate_merge_candidate_check_on => ResourceManager.GetString("Duplicate_merge_candidate_check_on", resourceCulture);
    /// <summary>統合候補一覧の右クリックメニューで、選択行のグループのSELECTをオフにする項目の文言です。</summary>
    public static string Duplicate_merge_candidate_check_off => ResourceManager.GetString("Duplicate_merge_candidate_check_off", resourceCulture);
    /// <summary>統合候補一覧の件数表示の書式です。{0}は表示中のグループ数、{1}は表示中でSELECTがオンのグループ数です。</summary>
    public static string Duplicate_merge_candidate_summary => ResourceManager.GetString("Duplicate_merge_candidate_summary", resourceCulture);
    /// <summary>統合候補一覧の検索欄の名前です。</summary>
    public static string Duplicate_merge_candidate_search => ResourceManager.GetString("Duplicate_merge_candidate_search", resourceCulture);
    /// <summary>統合候補一覧の除外用の検索欄の名前（アクセシブル名とツールチップ）です。</summary>
    public static string Duplicate_merge_candidate_exclude_search => ResourceManager.GetString("Duplicate_merge_candidate_exclude_search", resourceCulture);
    /// <summary>統合候補一覧の除外用の検索欄が空のときに表示するプレースホルダーです。</summary>
    public static string Duplicate_merge_candidate_exclude_placeholder => ResourceManager.GetString("Duplicate_merge_candidate_exclude_placeholder", resourceCulture);
    /// <summary>統合候補一覧のSTATUS列で、安全と判断したグループに表示する文言です。</summary>
    public static string Duplicate_merge_candidate_status_safe => ResourceManager.GetString("Duplicate_merge_candidate_status_safe", resourceCulture);
    /// <summary>統合候補一覧のSTATUS列の補助情報で、保護対象（.bmx・.pmx・.txt）の同じ相対パスが別内容で衝突していることを示す語です。段階によらず付記します。</summary>
    public static string Duplicate_merge_candidate_status_protected_collision => ResourceManager.GetString("Duplicate_merge_candidate_status_protected_collision", resourceCulture);
    /// <summary>代表TITLEがフォルダ間で異なる場合の付記です。</summary>
    public static string Duplicate_merge_candidate_title_mismatch => ResourceManager.GetString("Duplicate_merge_candidate_title_mismatch", resourceCulture);
    /// <summary>代表ARTISTがフォルダ間で異なる場合の付記です。</summary>
    public static string Duplicate_merge_candidate_artist_mismatch => ResourceManager.GetString("Duplicate_merge_candidate_artist_mismatch", resourceCulture);
    /// <summary>STATUSの段階の文言に、補助情報をまとめた一つの括弧を添える書式です。{0}は段階の文言、{1}は「, 」でつないだ補助情報です。</summary>
    public static string Duplicate_merge_candidate_status_note_format => ResourceManager.GetString("Duplicate_merge_candidate_status_note_format", resourceCulture);
    /// <summary>STATUSの補助情報で、衝突した同名のWAVとOGGがすべて同等と判定されたことを示す語です。段階によらず付記します。</summary>
    public static string Duplicate_merge_candidate_status_audio_equivalent => ResourceManager.GetString("Duplicate_merge_candidate_status_audio_equivalent", resourceCulture);
    /// <summary>STATUSのツールチップの末尾に、同等と判定した同名のWAVとOGGの組数を示す書式です。</summary>
    public static string Duplicate_merge_candidate_tooltip_audio_equivalent_format => ResourceManager.GetString("Duplicate_merge_candidate_tooltip_audio_equivalent_format", resourceCulture);
    /// <summary>統合候補一覧の衝突名数の説明です。</summary>
    public static string Duplicate_merge_candidate_conflicts_tooltip => ResourceManager.GetString("Duplicate_merge_candidate_conflicts_tooltip", resourceCulture);
    /// <summary>統合候補一覧の同等率の内訳です。{0}は同等率、{1}は同等、{2}は非同等、{3}は衝突の名前数です。</summary>
    public static string Duplicate_merge_candidate_equivalence_tooltip_format => ResourceManager.GetString("Duplicate_merge_candidate_equivalence_tooltip_format", resourceCulture);
    /// <summary>同等性検査を省略した場合の案内です。{0}はチェック欄のラベルです。</summary>
    public static string Duplicate_merge_candidate_equivalence_unchecked_format => ResourceManager.GetString("Duplicate_merge_candidate_equivalence_unchecked_format", resourceCulture);
    /// <summary>統合候補一覧の「衝突WAV/OGGの同等性を検査」のチェックの文言です。</summary>
    public static string Duplicate_merge_candidate_audio_equivalence => ResourceManager.GetString("Duplicate_merge_candidate_audio_equivalence", resourceCulture);
    /// <summary>「衝突WAV/OGGの同等性を検査」のチェックのツールチップです。</summary>
    public static string Duplicate_merge_candidate_audio_equivalence_tooltip => ResourceManager.GetString("Duplicate_merge_candidate_audio_equivalence_tooltip", resourceCulture);
    /// <summary>統合候補一覧の「衝突整理」の選択欄のラベルです。</summary>
    public static string Duplicate_merge_candidate_collision_cleanup => ResourceManager.GetString("Duplicate_merge_candidate_collision_cleanup", resourceCulture);
    /// <summary>「衝突整理」の選択欄のツールチップです。</summary>
    public static string Duplicate_merge_candidate_collision_cleanup_tooltip => ResourceManager.GetString("Duplicate_merge_candidate_collision_cleanup_tooltip", resourceCulture);
    /// <summary>「衝突整理」の選択肢「両方残す」です。</summary>
    public static string Duplicate_merge_candidate_collision_cleanup_keep_both => ResourceManager.GetString("Duplicate_merge_candidate_collision_cleanup_keep_both", resourceCulture);
    /// <summary>「衝突整理」の選択肢「OGGを残す」です。</summary>
    public static string Duplicate_merge_candidate_collision_cleanup_keep_ogg => ResourceManager.GetString("Duplicate_merge_candidate_collision_cleanup_keep_ogg", resourceCulture);
    /// <summary>「衝突整理」の選択肢「WAVを残す」です。</summary>
    public static string Duplicate_merge_candidate_collision_cleanup_keep_wav => ResourceManager.GetString("Duplicate_merge_candidate_collision_cleanup_keep_wav", resourceCulture);
    /// <summary>統合候補一覧・整理候補一覧の「削除」の選択欄のラベルです。</summary>
    public static string Duplicate_merge_candidate_delete_method => ResourceManager.GetString("Duplicate_merge_candidate_delete_method", resourceCulture);
    /// <summary>「削除」の選択欄のツールチップです。</summary>
    public static string Duplicate_merge_candidate_delete_method_tooltip => ResourceManager.GetString("Duplicate_merge_candidate_delete_method_tooltip", resourceCulture);
    /// <summary>「削除」の選択肢「ごみ箱へ移動」です。</summary>
    public static string Duplicate_merge_candidate_delete_method_recycle_bin => ResourceManager.GetString("Duplicate_merge_candidate_delete_method_recycle_bin", resourceCulture);
    /// <summary>「削除」の選択肢「完全に削除」です。</summary>
    public static string Duplicate_merge_candidate_delete_method_permanent => ResourceManager.GetString("Duplicate_merge_candidate_delete_method_permanent", resourceCulture);
    /// <summary>統合候補一覧のSTATUSで使う「要注意」の段階名です。</summary>
    public static string Duplicate_merge_candidate_status_caution => ResourceManager.GetString("Duplicate_merge_candidate_status_caution", resourceCulture);
    /// <summary>統合候補一覧のSTATUSで使う「統合不可」の段階名です。</summary>
    public static string Duplicate_merge_candidate_status_unmergeable => ResourceManager.GetString("Duplicate_merge_candidate_status_unmergeable", resourceCulture);
    /// <summary>要注意・統合不可のSTATUS書式です。{0}は段階名、{1}は成立した理由の名前を「, 」で結んだものです。</summary>
    public static string Duplicate_merge_candidate_status_reasons_format => ResourceManager.GetString("Duplicate_merge_candidate_status_reasons_format", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、フォルダの本体または配下にリンクがある理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_link => ResourceManager.GetString("Duplicate_merge_candidate_reason_link", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、登録範囲のフォルダがグループ内に二つ以上ある理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_registered_root => ResourceManager.GetString("Duplicate_merge_candidate_reason_registered_root", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、グループ内のフォルダ同士が同一か親子である理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_parent_child => ResourceManager.GetString("Duplicate_merge_candidate_reason_parent_child", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、同じ相対パスがファイルとフォルダで衝突する理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_type_conflict => ResourceManager.GetString("Duplicate_merge_candidate_reason_type_conflict", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、別のグループのフォルダと同一か親子である理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_other_group => ResourceManager.GetString("Duplicate_merge_candidate_reason_other_group", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、権限や読取りの失敗により確認できない項目がある理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_unreadable => ResourceManager.GetString("Duplicate_merge_candidate_reason_unreadable", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、移動元の譜面が親ディレクトリ参照を持つ理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_parent_reference => ResourceManager.GetString("Duplicate_merge_candidate_reason_parent_reference", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、統合で同名音源の候補が増える理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_audio_extension => ResourceManager.GetString("Duplicate_merge_candidate_reason_audio_extension", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、同じ相対パスのファイルの内容が異なる理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_content_conflict => ResourceManager.GetString("Duplicate_merge_candidate_reason_content_conflict", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、ファイルを持つフォルダの間に同一内容のファイルがない理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_no_shared_content => ResourceManager.GetString("Duplicate_merge_candidate_reason_no_shared_content", resourceCulture);
    /// <summary>統合候補一覧の確認結果で、移動元の配下に譜面を持つ別のフォルダがある理由の短い名前です。</summary>
    public static string Duplicate_merge_candidate_reason_nested_chart_folder => ResourceManager.GetString("Duplicate_merge_candidate_reason_nested_chart_folder", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、リンクがある理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_link_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_link_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、登録範囲のフォルダが二つ以上ある理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_registered_root_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_registered_root_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、グループ内のフォルダ同士が同一か親子である理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_parent_child_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_parent_child_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、同じ相対パスがファイルとフォルダで衝突する理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_type_conflict_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_type_conflict_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、別のグループのフォルダと同一か親子である理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_other_group_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_other_group_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、確認できない項目がある理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_unreadable_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_unreadable_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、移動元の譜面が親ディレクトリ参照を持つ理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_parent_reference_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_parent_reference_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、統合で同名音源の候補が増え、再生に使われる音源が変わる可能性を伝える説明です。</summary>
    public static string Duplicate_merge_candidate_reason_audio_extension_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_audio_extension_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、同じ相対パスのファイルの内容が異なる理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_content_conflict_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_content_conflict_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、ファイルを持つフォルダの間に同一内容のファイルがない理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_no_shared_content_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_no_shared_content_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、移動元の配下に譜面を持つ別のフォルダがある理由の説明です。</summary>
    public static string Duplicate_merge_candidate_reason_nested_chart_folder_description => ResourceManager.GetString("Duplicate_merge_candidate_reason_nested_chart_folder_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、同じ名前の .bmx・.pmx・.txt が複数のフォルダにあり内容が異なる旨の見出しです。</summary>
    public static string Duplicate_merge_candidate_protected_collision_description => ResourceManager.GetString("Duplicate_merge_candidate_protected_collision_description", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、スマート上書きと連番名での保持が有効なときに、内容が異なる同名の .bmx・.pmx・.txt が両方残る旨の説明です。</summary>
    public static string Duplicate_merge_candidate_overwrite_note_renamed => ResourceManager.GetString("Duplicate_merge_candidate_overwrite_note_renamed", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、スマート上書きが無効なときに、内容が異なる同名のファイルが移動元のファイルで上書きされる旨の説明です。</summary>
    public static string Duplicate_merge_candidate_overwrite_note_source => ResourceManager.GetString("Duplicate_merge_candidate_overwrite_note_source", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、スマート上書きが有効なときに、内容が異なる同名のファイルは更新日時の新しい方だけが残る旨の説明です。</summary>
    public static string Duplicate_merge_candidate_overwrite_note_newer => ResourceManager.GetString("Duplicate_merge_candidate_overwrite_note_newer", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、安全のグループに比較が必要な同名ファイルがなかった旨の文言です。</summary>
    public static string Duplicate_merge_candidate_safe_not_compared => ResourceManager.GetString("Duplicate_merge_candidate_safe_not_compared", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、安全のグループで比較した同名ファイルの組の数と比較方法が一つの場合の書式です。{0}は組の数、{1}は比較方法の名前です。</summary>
    public static string Duplicate_merge_candidate_safe_compared_single_format => ResourceManager.GetString("Duplicate_merge_candidate_safe_compared_single_format", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、比較方法が混在する場合の見出しの書式です。{0}は比較した同名ファイルの組の数です。</summary>
    public static string Duplicate_merge_candidate_safe_compared_header_format => ResourceManager.GetString("Duplicate_merge_candidate_safe_compared_header_format", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、比較方法ごとの組の数の書式です。{0}は比較方法の名前、{1}は組の数です。</summary>
    public static string Duplicate_merge_candidate_safe_compared_method_format => ResourceManager.GetString("Duplicate_merge_candidate_safe_compared_method_format", resourceCulture);
    /// <summary>統合候補一覧の比較方法で、サイズと更新日時の一致だけで同一とみなす方法の名前です。</summary>
    public static string Duplicate_merge_candidate_method_size_and_time => ResourceManager.GetString("Duplicate_merge_candidate_method_size_and_time", resourceCulture);
    /// <summary>統合候補一覧の比較方法で、ファイルの全量を読んで比べる方法の名前です。</summary>
    public static string Duplicate_merge_candidate_method_full => ResourceManager.GetString("Duplicate_merge_candidate_method_full", resourceCulture);
    /// <summary>統合候補一覧の比較方法で、ファイルの先頭・中央・末尾の区間を読んで比べる方法の名前です。</summary>
    public static string Duplicate_merge_candidate_method_partial => ResourceManager.GetString("Duplicate_merge_candidate_method_partial", resourceCulture);
    /// <summary>統合候補一覧のSTATUSのツールチップで、一つの理由につき表示する件数を超えた分を省略する書式です。{0}は省略した件数です。</summary>
    public static string Duplicate_merge_candidate_tooltip_more_format => ResourceManager.GetString("Duplicate_merge_candidate_tooltip_more_format", resourceCulture);
    /// <summary>統合候補一覧のツールバーで、表示中でSELECTがオンのグループの安全性を確認するボタンの文言です。</summary>
    public static string Duplicate_merge_candidate_verify_selected => ResourceManager.GetString("Duplicate_merge_candidate_verify_selected", resourceCulture);
    /// <summary>統合候補一覧の右クリックメニューで、選択行のグループの安全性を確認する項目の文言です。</summary>
    public static string Duplicate_merge_candidate_verify_group => ResourceManager.GetString("Duplicate_merge_candidate_verify_group", resourceCulture);
    /// <summary>統合候補一覧のツールバーで、高速化のための簡易チェックのチェックボックスの文言です。説明はツールチップに置きます。</summary>
    public static string Duplicate_merge_candidate_quick_compare => ResourceManager.GetString("Duplicate_merge_candidate_quick_compare", resourceCulture);
    /// <summary>高速化のための簡易チェックのツールチップです。サイズと更新日時が同じファイルを、内容を読まずに同一とみなすことを説明します。</summary>
    public static string Duplicate_merge_candidate_quick_compare_tooltip => ResourceManager.GetString("Duplicate_merge_candidate_quick_compare_tooltip", resourceCulture);
    /// <summary>高速化のための簡易チェックをオンにしたときに案内する警告です。内容が異なるファイルを同一と判定しうること、破損による不一致を見逃すこと、オフのままを推奨することを伝えます。</summary>
    public static string Duplicate_merge_candidate_quick_compare_notice => ResourceManager.GetString("Duplicate_merge_candidate_quick_compare_notice", resourceCulture);
    /// <summary>統合候補一覧の安全性確認の進捗画面の題名です。</summary>
    public static string Duplicate_merge_candidate_verify_progress_title => ResourceManager.GetString("Duplicate_merge_candidate_verify_progress_title", resourceCulture);
    /// <summary>統合候補一覧の安全性確認の進捗画面で、処理の内容を示す文言です。</summary>
    public static string Duplicate_merge_candidate_verify_progress_label => ResourceManager.GetString("Duplicate_merge_candidate_verify_progress_label", resourceCulture);
    /// <summary>統合候補一覧の安全性確認の終了時の案内です。{0}は確認した数、{1}は安全、{2}は要注意、{3}は統合不可の数です。</summary>
    public static string Duplicate_merge_candidate_verify_result_format => ResourceManager.GetString("Duplicate_merge_candidate_verify_result_format", resourceCulture);
    /// <summary>統合候補一覧の安全性確認を取り消したときの案内です。{0}は確認した数、{1}は安全、{2}は要注意、{3}は統合不可、{4}は着手しなかった数です。</summary>
    public static string Duplicate_merge_candidate_verify_result_cancelled_format => ResourceManager.GetString("Duplicate_merge_candidate_verify_result_cancelled_format", resourceCulture);
    /// <summary>優先統合先のウィンドウの題名です。</summary>
    public static string Duplicate_merge_preferred_destination_title => ResourceManager.GetString("Duplicate_merge_preferred_destination_title", resourceCulture);
    /// <summary>優先統合先のウィンドウで、登録の意味を説明する文言です。</summary>
    public static string Duplicate_merge_preferred_destination_description => ResourceManager.GetString("Duplicate_merge_preferred_destination_description", resourceCulture);
    /// <summary>統合候補一覧のツールバーで、表示中でSELECTがオンのグループを整理するボタンの文言です。</summary>
    public static string Duplicate_batch_organize_selected => ResourceManager.GetString("Duplicate_batch_organize_selected", resourceCulture);
    /// <summary>重複グループの一括整理の進捗画面と結果の案内の題名です。</summary>
    public static string Duplicate_batch_organize_title => ResourceManager.GetString("Duplicate_batch_organize_title", resourceCulture);
    /// <summary>重複グループの一括整理の進捗画面の本文です。</summary>
    public static string Duplicate_batch_organize_progress_label => ResourceManager.GetString("Duplicate_batch_organize_progress_label", resourceCulture);
    /// <summary>重複グループの一括整理の進捗の書式です。{0}は何番目か、{1}は総数、{2}はKEEPのフォルダ名です。</summary>
    public static string Duplicate_batch_organize_progress_group_format => ResourceManager.GetString("Duplicate_batch_organize_progress_group_format", resourceCulture);
    /// <summary>重複グループの一括整理で、全グループの物理処理の後、ライブラリへの反映と必須保守を行っている間の進捗の文言です。この間は取消できません。</summary>
    public static string Duplicate_batch_organize_progress_applying => ResourceManager.GetString("Duplicate_batch_organize_progress_applying", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、整理するグループ数を示す行です。{0}はグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_groups_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_groups_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、二フォルダ以上のグループの統合を示す行です。{0}はそのグループ数、{1}は移動元のフォルダの合計です。</summary>
    public static string Duplicate_batch_organize_confirm_merge_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_merge_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、同じフォルダにある重複した譜面をごみ箱へ送る旨の行です。</summary>
    public static string Duplicate_batch_organize_confirm_trash => ResourceManager.GetString("Duplicate_batch_organize_confirm_trash", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、同じフォルダにある重複した譜面を完全に削除する旨の行です。</summary>
    public static string Duplicate_batch_organize_confirm_permanent => ResourceManager.GetString("Duplicate_batch_organize_confirm_permanent", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、同名で衝突したWAVとOGGの衝突整理でOGGを残しWAVをごみ箱へ送る旨の行です。{0}は指定するグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_audio_keep_ogg_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_audio_keep_ogg_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、同名で衝突したWAVとOGGの衝突整理でWAVを残しOGGをごみ箱へ送る旨の行です。{0}は指定するグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_audio_keep_wav_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_audio_keep_wav_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、同名で衝突したWAVとOGGの衝突整理でOGGを残しWAVを完全に削除する旨の行です。{0}は指定するグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_audio_keep_ogg_permanent_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_audio_keep_ogg_permanent_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、同名で衝突したWAVとOGGの衝突整理でWAVを残しOGGを完全に削除する旨の行です。{0}は指定するグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_audio_keep_wav_permanent_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_audio_keep_wav_permanent_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文の警告用の本文で、衝突整理の指定に同等と判定されていない同名のWAVとOGGを含み、それも一方だけが残る旨の行です。{0}はそのグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_audio_unequal_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_audio_unequal_format", resourceCulture);
    /// <summary>一括整理と重複音源の整理の確認文の警告用の本文の先頭に、「完全に削除」を選んだときだけ加える行です。</summary>
    public static string Duplicate_batch_organize_confirm_permanent_warning => ResourceManager.GetString("Duplicate_batch_organize_confirm_permanent_warning", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、未確認と要注意のグループを含む旨の行です。{0}は未確認、{1}は要注意のグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_unverified_caution_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_unverified_caution_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、未確認のグループだけを含む旨の行です。{0}は未確認のグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_unverified_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_unverified_format", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、要注意のグループだけを含む旨の行です。{0}は要注意のグループ数です。</summary>
    public static string Duplicate_batch_organize_confirm_caution_format => ResourceManager.GetString("Duplicate_batch_organize_confirm_caution_format", resourceCulture);
    /// <summary>要注意または未確認のグループを整理する際のチェック欄の文言です。</summary>
    public static string Duplicate_batch_organize_acknowledgment => ResourceManager.GetString("Duplicate_batch_organize_acknowledgment", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、スマート上書きが無効なときに、内容が異なる同名のファイルが移動元のファイルで上書きされる旨の行です。</summary>
    public static string Duplicate_batch_organize_confirm_collision_source => ResourceManager.GetString("Duplicate_batch_organize_confirm_collision_source", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、スマート上書きが有効なときに、内容が異なる同名のファイルは更新日時の新しい方だけが残る旨の行です。</summary>
    public static string Duplicate_batch_organize_confirm_collision_newer => ResourceManager.GetString("Duplicate_batch_organize_confirm_collision_newer", resourceCulture);
    /// <summary>重複グループの一括整理の確認文で、内容が異なる同名の .bmx・.pmx・.txt が連番名で両方残る旨の行です。</summary>
    public static string Duplicate_batch_organize_confirm_collision_renamed => ResourceManager.GetString("Duplicate_batch_organize_confirm_collision_renamed", resourceCulture);
    /// <summary>重複グループの一括整理の結果の見出しです。{0}は整理したグループ数、{1}から{5}は完了・一部完了・スキップ・失敗・未処理の数です。</summary>
    public static string Duplicate_batch_organize_result_format => ResourceManager.GetString("Duplicate_batch_organize_result_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、ごみ箱へ送った重複した譜面の数を示す行です。{0}は譜面の数です。</summary>
    public static string Duplicate_batch_organize_result_trashed_format => ResourceManager.GetString("Duplicate_batch_organize_result_trashed_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果へ加える、衝突整理でごみ箱へ送った音源の合計の行です。{0}は件数です。</summary>
    public static string Duplicate_batch_organize_result_trashed_audio_format => ResourceManager.GetString("Duplicate_batch_organize_result_trashed_audio_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、完全に削除した重複した譜面の数を示す行です。{0}は譜面の数です。</summary>
    public static string Duplicate_batch_organize_result_deleted_format => ResourceManager.GetString("Duplicate_batch_organize_result_deleted_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果へ加える、衝突整理で完全に削除した音源の合計の行です。{0}は件数です。</summary>
    public static string Duplicate_batch_organize_result_deleted_audio_format => ResourceManager.GetString("Duplicate_batch_organize_result_deleted_audio_format", resourceCulture);
    /// <summary>重複グループの一括整理を取り消した旨を、結果へ加える文言です。</summary>
    public static string Duplicate_batch_organize_result_canceled => ResourceManager.GetString("Duplicate_batch_organize_result_canceled", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、詳細の最大件数を超えたグループをログへ案内する行です。{0}は超えたグループ数です。</summary>
    public static string Duplicate_batch_organize_result_more_format => ResourceManager.GetString("Duplicate_batch_organize_result_more_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果の詳細で、理由のないグループの行です。{0}はKEEPのパス、{1}はグループの状態です。</summary>
    public static string Duplicate_batch_organize_result_group_format => ResourceManager.GetString("Duplicate_batch_organize_result_group_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果の詳細で、理由のあるグループの行です。{0}はKEEPのパス、{1}はグループの状態、{2}は理由です。</summary>
    public static string Duplicate_batch_organize_result_group_reason_format => ResourceManager.GetString("Duplicate_batch_organize_result_group_reason_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果の詳細で、統合せずに残した移動元の行です。{0}は移動元のパス、{1}は理由です。</summary>
    public static string Duplicate_batch_organize_result_source_format => ResourceManager.GetString("Duplicate_batch_organize_result_source_format", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、グループの状態「完了」の文言です。</summary>
    public static string Duplicate_batch_organize_status_completed => ResourceManager.GetString("Duplicate_batch_organize_status_completed", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、グループの状態「一部完了」の文言です。</summary>
    public static string Duplicate_batch_organize_status_partial => ResourceManager.GetString("Duplicate_batch_organize_status_partial", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、グループの状態「スキップ」の文言です。</summary>
    public static string Duplicate_batch_organize_status_skipped => ResourceManager.GetString("Duplicate_batch_organize_status_skipped", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、グループの状態「失敗」の文言です。</summary>
    public static string Duplicate_batch_organize_status_failed => ResourceManager.GetString("Duplicate_batch_organize_status_failed", resourceCulture);
    /// <summary>重複グループの一括整理の結果で、グループの状態「未処理」の文言です。</summary>
    public static string Duplicate_batch_organize_status_unprocessed => ResourceManager.GetString("Duplicate_batch_organize_status_unprocessed", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、リンク（シンボリックリンク・ジャンクション）が見つかったことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_link => ResourceManager.GetString("Duplicate_batch_organize_reason_link", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、リンクの有無を確認できなかったことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_link_unchecked => ResourceManager.GetString("Duplicate_batch_organize_reason_link_unchecked", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、移動元が登録ルートであることを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_registered_root => ResourceManager.GetString("Duplicate_batch_organize_reason_registered_root", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、同じグループのフォルダ同士が同一または親子であることを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_nested => ResourceManager.GetString("Duplicate_batch_organize_reason_nested", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、別のグループのフォルダを巻き込むことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_overlap => ResourceManager.GetString("Duplicate_batch_organize_reason_overlap", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、一フォルダのグループのフォルダがないことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_folder_missing => ResourceManager.GetString("Duplicate_batch_organize_reason_folder_missing", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、フォルダのパスが空または正規化できないことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_invalid_path => ResourceManager.GetString("Duplicate_batch_organize_reason_invalid_path", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、移動元がないことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_source_missing => ResourceManager.GetString("Duplicate_batch_organize_reason_source_missing", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、移動元の配下に所持譜面がないことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_charts_missing => ResourceManager.GetString("Duplicate_batch_organize_reason_charts_missing", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、統合先（KEEP）がないことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_destination_missing => ResourceManager.GetString("Duplicate_batch_organize_reason_destination_missing", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、同じ相対パスがファイルとフォルダで衝突することを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_type_conflict => ResourceManager.GetString("Duplicate_batch_organize_reason_type_conflict", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、変更の開始前の確認で拒否したことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_preflight => ResourceManager.GetString("Duplicate_batch_organize_reason_preflight", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、所持済みと記録された同じ譜面の実ファイルを確認できず見送ったことを示す文言です。{0}は統合元側の譜面のパスです。</summary>
    public static string Duplicate_batch_organize_reason_owned_file_missing => ResourceManager.GetString("Duplicate_batch_organize_reason_owned_file_missing", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、物理処理が予期せず失敗したことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_physical_failure => ResourceManager.GetString("Duplicate_batch_organize_reason_physical_failure", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、確定に失敗したことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_commit_failure => ResourceManager.GetString("Duplicate_batch_organize_reason_commit_failure", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、処理を始めなかったことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_not_processed => ResourceManager.GetString("Duplicate_batch_organize_reason_not_processed", resourceCulture);
    /// <summary>重複グループの一括整理の結果の理由で、重複した譜面の個別の削除に失敗があったことを示す文言です。</summary>
    public static string Duplicate_batch_organize_reason_delete_failure => ResourceManager.GetString("Duplicate_batch_organize_reason_delete_failure", resourceCulture);
    /// <summary>分裂配置のツリーのルートに表示する、分裂配置チェックの名称です。</summary>
    public static string Search_split_placement => ResourceManager.GetString("Search_split_placement", resourceCulture);
    /// <summary>分裂配置の探索の進捗画面の題名です。</summary>
    public static string Split_placement_search_progress_title => ResourceManager.GetString("Split_placement_search_progress_title", resourceCulture);
    /// <summary>分裂配置の探索の進捗画面で、処理の内容を示す文言です。</summary>
    public static string Split_placement_search_progress_label => ResourceManager.GetString("Split_placement_search_progress_label", resourceCulture);
    /// <summary>分裂配置の探索の進捗画面で、準備の段階を示す文言です。</summary>
    public static string Split_placement_search_progress_prepare => ResourceManager.GetString("Split_placement_search_progress_prepare", resourceCulture);
    /// <summary>分裂配置の探索の進捗画面で、照合の段階を示す書式です。{0}は照合を終えた候補フォルダの数、{1}は候補フォルダの総数です。</summary>
    public static string Split_placement_search_progress_match_format => ResourceManager.GetString("Split_placement_search_progress_match_format", resourceCulture);
    /// <summary>分裂配置の統合候補一覧からの一括整理で、選択した対象に未確認のグループがあるため整理を始めないことを案内する文言です。</summary>
    public static string Split_placement_batch_organize_unverified_notice => ResourceManager.GetString("Split_placement_batch_organize_unverified_notice", resourceCulture);
    /// <summary>分裂配置の探索条件の行で、共有率の入力の項目名です。</summary>
    public static string Split_placement_criteria_share_percent => ResourceManager.GetString("Split_placement_criteria_share_percent", resourceCulture);
    /// <summary>分裂配置の探索条件の行で、汎用名とみなすフォルダ数の入力の項目名です。</summary>
    public static string Split_placement_criteria_generic_folder_limit => ResourceManager.GetString("Split_placement_criteria_generic_folder_limit", resourceCulture);
    /// <summary>分裂配置の探索条件の行で、共有率の基準の入力の項目名です。</summary>
    public static string Split_placement_criteria_share_basis => ResourceManager.GetString("Split_placement_criteria_share_basis", resourceCulture);
    /// <summary>分裂配置の探索条件の共有率の基準で、判定用の音源集合が小さい方を基準にする選択肢の文言です。</summary>
    public static string Split_placement_criteria_basis_smaller => ResourceManager.GetString("Split_placement_criteria_basis_smaller", resourceCulture);
    /// <summary>分裂配置の探索条件の共有率の基準で、どちらのフォルダから見ても共有率を満たす（大きい方を基準にする）選択肢の文言です。</summary>
    public static string Split_placement_criteria_basis_both => ResourceManager.GetString("Split_placement_criteria_basis_both", resourceCulture);
    /// <summary>分裂配置の探索条件の行で、入力中の探索条件で探索し直すボタンの文言です。</summary>
    public static string Split_placement_research => ResourceManager.GetString("Split_placement_research", resourceCulture);
    /// <summary>メンテナンスのツリーで、同じフォルダ内の同名のWAVとOGGを探索するルートの見出しです。</summary>
    public static string Search_audio_duplicate => ResourceManager.GetString("Search_audio_duplicate", resourceCulture);
    /// <summary>重複音源チェックの整理候補一覧のノードと表の名前です。</summary>
    public static string Audio_duplicate_candidate_list => ResourceManager.GetString("Audio_duplicate_candidate_list", resourceCulture);
    /// <summary>整理候補一覧の件数表示の書式です。{0}は表示中のフォルダ数、{1}は選択中のフォルダ数です。</summary>
    public static string Audio_duplicate_candidate_summary => ResourceManager.GetString("Audio_duplicate_candidate_summary", resourceCulture);
    /// <summary>整理候補一覧のSTATUS列で、整理できないフォルダの段階名です。</summary>
    public static string Audio_duplicate_candidate_status_unorganizable => ResourceManager.GetString("Audio_duplicate_candidate_status_unorganizable", resourceCulture);
    /// <summary>整理候補一覧のSTATUS列で、リンクがあるため整理できない理由の語です。</summary>
    public static string Audio_duplicate_candidate_reason_link => ResourceManager.GetString("Audio_duplicate_candidate_reason_link", resourceCulture);
    /// <summary>整理候補一覧のSTATUS列で、確認できなかったため整理できない理由の語です。</summary>
    public static string Audio_duplicate_candidate_reason_unreadable => ResourceManager.GetString("Audio_duplicate_candidate_reason_unreadable", resourceCulture);
    /// <summary>整理候補一覧のSTATUS列で、同等と判定されていない同名のWAVとOGGがあることを示す語です。</summary>
    public static string Audio_duplicate_candidate_reason_non_equivalent => ResourceManager.GetString("Audio_duplicate_candidate_reason_non_equivalent", resourceCulture);
    /// <summary>整理候補一覧のSTATUSのツールチップで、同等と判定されていない衝突名の見出しです。</summary>
    public static string Audio_duplicate_candidate_non_equivalent_description => ResourceManager.GetString("Audio_duplicate_candidate_non_equivalent_description", resourceCulture);
    /// <summary>整理候補一覧の同等率の内訳です。{0}は同等率、{1}は同等、{2}は非同等、{3}は衝突の組数です。</summary>
    public static string Audio_duplicate_candidate_equivalence_tooltip_format => ResourceManager.GetString("Audio_duplicate_candidate_equivalence_tooltip_format", resourceCulture);
    /// <summary>統合候補一覧と整理候補一覧の右クリックメニューで、選択行の検査結果の詳細（WAVとOGGの組ごとの結果・理由・測定値）をTSVでコピーする項目の文言です。</summary>
    public static string Duplicate_merge_candidate_copy_details => ResourceManager.GetString("Duplicate_merge_candidate_copy_details", resourceCulture);

    /// <summary>音声を比較するウィンドウのタイトルと表示メニューの文言です。</summary>
    public static string AudioInspectionTitle => ResourceManager.GetString("AudioInspectionTitle", resourceCulture);
    /// <summary>検査対象の素材を試聴・比較する領域の見出しです。</summary>
    public static string AudioInspectionMaterials => ResourceManager.GetString("AudioInspectionMaterials", resourceCulture);
    /// <summary>検査結果の一覧の見出しです。</summary>
    public static string AudioInspectionPairs => ResourceManager.GetString("AudioInspectionPairs", resourceCulture);
    /// <summary>譜面の仮想整理結果を試聴・比較する領域の見出しです。</summary>
    public static string AudioInspectionCharts => ResourceManager.GetString("AudioInspectionCharts", resourceCulture);
    /// <summary>音声検査詳細窓の「判定」です。</summary>
    public static string AudioInspectionResult => ResourceManager.GetString("AudioInspectionResult", resourceCulture);
    /// <summary>検査結果一覧の素材名列の見出しです。</summary>
    public static string AudioInspectionName => ResourceManager.GetString("AudioInspectionName", resourceCulture);
    /// <summary>検査結果一覧の判定理由列の見出しです。</summary>
    public static string AudioInspectionReason => ResourceManager.GetString("AudioInspectionReason", resourceCulture);
    /// <summary>音声検査詳細窓の「音質の目安」です。</summary>
    public static string AudioInspectionHint => ResourceManager.GetString("AudioInspectionHint", resourceCulture);
    /// <summary>音声検査詳細窓の「対象フォルダ／KEEP」です。</summary>
    public static string AudioInspectionGroup => ResourceManager.GetString("AudioInspectionGroup", resourceCulture);
    /// <summary>検査値と素材のパスを表示する領域を展開するための見出しです。</summary>
    public static string AudioInspectionRaw => ResourceManager.GetString("AudioInspectionRaw", resourceCulture);
    /// <summary>素材の比較表で諸元の名前を表示する列の見出しです。</summary>
    public static string AudioInspectionItem => ResourceManager.GetString("AudioInspectionItem", resourceCulture);
    /// <summary>素材の比較表で再生時間を表示する項目名です。</summary>
    public static string AudioInspectionDuration => ResourceManager.GetString("AudioInspectionDuration", resourceCulture);
    /// <summary>素材の比較表でサンプルレートを表示する項目名です。</summary>
    public static string AudioInspectionRate => ResourceManager.GetString("AudioInspectionRate", resourceCulture);
    /// <summary>素材の比較表でチャンネル数を表示する項目名です。</summary>
    public static string AudioInspectionChannels => ResourceManager.GetString("AudioInspectionChannels", resourceCulture);
    /// <summary>素材の比較表でファイルサイズを表示する項目名です。</summary>
    public static string AudioInspectionSize => ResourceManager.GetString("AudioInspectionSize", resourceCulture);
    /// <summary>素材の比較表でサンプルフレーム数を表示する項目名です。</summary>
    public static string AudioInspectionFrames => ResourceManager.GetString("AudioInspectionFrames", resourceCulture);
    /// <summary>素材の比較表で音声形式を表示する項目名です。</summary>
    public static string AudioInspectionFormat => ResourceManager.GetString("AudioInspectionFormat", resourceCulture);
    /// <summary>素材の比較表でビット深度を表示する項目名です。</summary>
    public static string AudioInspectionBitDepth => ResourceManager.GetString("AudioInspectionBitDepth", resourceCulture);
    /// <summary>素材の比較表でビットレートを表示する項目名です。</summary>
    public static string AudioInspectionBitrate => ResourceManager.GetString("AudioInspectionBitrate", resourceCulture);
    /// <summary>長さについての検査値です。{0} は OGG から WAV を引いたフレーム数差、{1} は超過部分が無音かどうかです。</summary>
    public static string AudioInspectionLengthStats => ResourceManager.GetString("AudioInspectionLengthStats", resourceCulture);
    /// <summary>音量と相関についての検査値です。{0} は相関係数、{1} は全帯域の音量比、{2} は低域の音量比です。</summary>
    public static string AudioInspectionLevelStats => ResourceManager.GetString("AudioInspectionLevelStats", resourceCulture);
    /// <summary>低域の波形と区間ごとの音量についての検査値です。{0} と {1} は 1 kHz と 4 kHz の低域誤差比、{2} は区間最小音量比です。</summary>
    public static string AudioInspectionErrorStats => ResourceManager.GetString("AudioInspectionErrorStats", resourceCulture);
    /// <summary>素材の比較で WAV 側を選択するラベルです。</summary>
    public static string AudioInspectionListenA => ResourceManager.GetString("AudioInspectionListenA", resourceCulture);
    /// <summary>素材の比較で OGG 側を選択するラベルです。</summary>
    public static string AudioInspectionListenB => ResourceManager.GetString("AudioInspectionListenB", resourceCulture);
    /// <summary>譜面の比較で WAV を残す側を選択するラベルです。</summary>
    public static string AudioInspectionKeepA => ResourceManager.GetString("AudioInspectionKeepA", resourceCulture);
    /// <summary>譜面の比較で OGG を残す側を選択するラベルです。</summary>
    public static string AudioInspectionKeepB => ResourceManager.GetString("AudioInspectionKeepB", resourceCulture);
    /// <summary>素材または譜面の試聴を開始する操作名です。</summary>
    public static string AudioInspectionPlay => ResourceManager.GetString("AudioInspectionPlay", resourceCulture);
    /// <summary>音声検査詳細窓の「一時停止」です。</summary>
    public static string AudioInspectionPause => ResourceManager.GetString("AudioInspectionPause", resourceCulture);
    /// <summary>試聴を停止するか、試聴用の譜面音声の準備を取り消す操作名です。</summary>
    public static string AudioInspectionStop => ResourceManager.GetString("AudioInspectionStop", resourceCulture);
    /// <summary>音声検査詳細窓の「比較の再生位置」です。</summary>
    public static string AudioInspectionPosition => ResourceManager.GetString("AudioInspectionPosition", resourceCulture);
    /// <summary>波形を左右に並べて表示するための選択肢です。</summary>
    public static string AudioInspectionSeparate => ResourceManager.GetString("AudioInspectionSeparate", resourceCulture);
    /// <summary>音声検査詳細窓の「重ね合わせ」です。</summary>
    public static string AudioInspectionOverlay => ResourceManager.GetString("AudioInspectionOverlay", resourceCulture);
    /// <summary>共通区間の差分波形を表示するための選択肢です。</summary>
    public static string AudioInspectionDifference => ResourceManager.GetString("AudioInspectionDifference", resourceCulture);
    /// <summary>比較試聴の音量補正を切り替えるラベルです。</summary>
    public static string AudioInspectionLevel => ResourceManager.GetString("AudioInspectionLevel", resourceCulture);
    /// <summary>音声検査詳細窓の「同じ再生区間の平均音量（RMS）で大きい側を下げます。波形と判定は補正しません。」です。</summary>
    public static string AudioInspectionLevelHint => ResourceManager.GetString("AudioInspectionLevelHint", resourceCulture);
    /// <summary>音声検査詳細窓の「曲を準備中」です。</summary>
    public static string AudioInspectionProgress => ResourceManager.GetString("AudioInspectionProgress", resourceCulture);
    /// <summary>音声検査詳細窓の「他の音声またはライブラリ操作が実行中です。終了後に再操作してください。」です。</summary>
    public static string AudioInspectionBusy => ResourceManager.GetString("AudioInspectionBusy", resourceCulture);
    /// <summary>音声検査詳細窓の「音源を読み取れないか、復号できません。」です。</summary>
    public static string AudioInspectionMissing => ResourceManager.GetString("AudioInspectionMissing", resourceCulture);
    /// <summary>曲の比較で「見つからず省略した音源：{0}」を表示します。</summary>
    public static string AudioInspectionOmittedMissing => ResourceManager.GetString("AudioInspectionOmittedMissing", resourceCulture);
    /// <summary>曲の比較で「読み取れず省略した音源：{0}」を表示します。</summary>
    public static string AudioInspectionOmittedUnreadable => ResourceManager.GetString("AudioInspectionOmittedUnreadable", resourceCulture);
    /// <summary>曲の比較で「残す予定の音源が見つかりません：{0}」を表示します。</summary>
    public static string AudioInspectionMissingKept => ResourceManager.GetString("AudioInspectionMissingKept", resourceCulture);
    /// <summary>音声検査詳細窓の「この配置では仮想整理を作れません。候補を再確認してください。」です。</summary>
    public static string AudioInspectionPlacement => ResourceManager.GetString("AudioInspectionPlacement", resourceCulture);
    /// <summary>音声検査詳細窓の「再生できる発音がありません。」です。</summary>
    public static string AudioInspectionNoAudio => ResourceManager.GetString("AudioInspectionNoAudio", resourceCulture);
    /// <summary>音声検査詳細窓の「PCMが比較上限を超えます。必要量／残り上限：」です。</summary>
    public static string AudioInspectionTooLong => ResourceManager.GetString("AudioInspectionTooLong", resourceCulture);
    /// <summary>音声検査詳細窓の「一時PCMを保存または読み取りできません。一時フォルダーと空き容量を確認してください。」です。</summary>
    public static string AudioInspectionTemporary => ResourceManager.GetString("AudioInspectionTemporary", resourceCulture);
    /// <summary>音声検査詳細窓の「比較の準備ができませんでした。」です。</summary>
    public static string AudioInspectionPrepareFailed => ResourceManager.GetString("AudioInspectionPrepareFailed", resourceCulture);
    /// <summary>音声検査詳細窓の「試聴できませんでした。」です。</summary>
    public static string AudioInspectionPlaybackFailed => ResourceManager.GetString("AudioInspectionPlaybackFailed", resourceCulture);
    /// <summary>波形の時間軸、振幅軸、網掛けと差分の説明です。{0} は共通振幅の上限です。</summary>
    public static string AudioInspectionWaveHint => ResourceManager.GetString("AudioInspectionWaveHint", resourceCulture);
    /// <summary>音声検査詳細窓の「この組の差分を表示できません（片側が未取得、またはレート・チャンネル配置が非対応）。」です。</summary>
    public static string AudioInspectionUnavailable => ResourceManager.GetString("AudioInspectionUnavailable", resourceCulture);
    /// <summary>音声検査詳細窓の「差分だけOGGを48 kHzに変換。検査時の判定には反映しません。」です。</summary>
    public static string AudioInspectionResampled => ResourceManager.GetString("AudioInspectionResampled", resourceCulture);
    /// <summary>波形比較の要約です。{0} は共通区間の残差 RMS の値です。</summary>
    public static string AudioInspectionDelta => ResourceManager.GetString("AudioInspectionDelta", resourceCulture);
    /// <summary>音声検査詳細窓の「片側だけの末尾 … 秒、ピーク … dBFS。」です。</summary>
    public static string AudioInspectionTail => ResourceManager.GetString("AudioInspectionTail", resourceCulture);
    /// <summary>音声検査詳細窓の「現在のファイルサイズが検査時と異なります。必要なら再検査してください。」です。</summary>
    public static string AudioInspectionChanged => ResourceManager.GetString("AudioInspectionChanged", resourceCulture);
    /// <summary>音声検査詳細窓の「選んだうち … グループに組の診断がありません。」です。</summary>
    public static string AudioInspectionNoDiagnostics => ResourceManager.GetString("AudioInspectionNoDiagnostics", resourceCulture);
    /// <summary>音声検査詳細窓の「両版で採用元が変わる音源」です。</summary>
    public static string AudioInspectionSources => ResourceManager.GetString("AudioInspectionSources", resourceCulture);
    /// <summary>検査結果の詳細をコピーする対象に、組の診断が一件もないときの案内です。</summary>
    public static string Duplicate_merge_candidate_copy_details_none => ResourceManager.GetString("Duplicate_merge_candidate_copy_details_none", resourceCulture);
    /// <summary>検査結果の詳細で、同名のWAVとOGGの組を同等と判定した結果の名前です。</summary>
    public static string Duplicate_merge_candidate_audio_result_equivalent => ResourceManager.GetString("Duplicate_merge_candidate_audio_result_equivalent", resourceCulture);
    /// <summary>検査結果の詳細で、同名のWAVとOGGの組を同等と判定しなかった結果の名前です。</summary>
    public static string Duplicate_merge_candidate_audio_result_non_equivalent => ResourceManager.GetString("Duplicate_merge_candidate_audio_result_non_equivalent", resourceCulture);
    /// <summary>同名のWAVとOGGの組で、ファイルの読取りが入出力の失敗で終わり判定できなかった結果の名前です。ツールチップの内訳では理由名にも使います。</summary>
    public static string Duplicate_merge_candidate_audio_result_read_failure => ResourceManager.GetString("Duplicate_merge_candidate_audio_result_read_failure", resourceCulture);
    /// <summary>同等と判定しなかった理由で、WAVを復号できないことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_wav_undecodable => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_wav_undecodable", resourceCulture);
    /// <summary>同等と判定しなかった理由で、OGGを復号できないことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_ogg_undecodable => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_ogg_undecodable", resourceCulture);
    /// <summary>同等と判定しなかった理由で、WAVとOGGのチャンネル数が異なることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_channel_mismatch => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_channel_mismatch", resourceCulture);
    /// <summary>同等と判定しなかった理由で、3チャンネル以上のため比べないことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_multi_channel => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_multi_channel", resourceCulture);
    /// <summary>同等と判定しなかった理由で、比べる対象外のサンプルレートの組であることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_unsupported_rates => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_unsupported_rates", resourceCulture);
    /// <summary>同等と判定しなかった理由で、比べる範囲に当たらない長さの違いがあり比較を打ち切ったことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_length_mismatch => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_length_mismatch", resourceCulture);
    /// <summary>同等と判定しなかった理由で、長さの違いの超過分に音があり比較を打ち切ったことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_length_excess_audible => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_length_excess_audible", resourceCulture);
    /// <summary>同等と判定しなかった理由で、比べる範囲に非数・無限大のサンプルがあることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_non_finite => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_non_finite", resourceCulture);
    /// <summary>同等と判定しなかった理由で、WAVとOGGの一方だけが無音であることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_one_side_silent => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_one_side_silent", resourceCulture);
    /// <summary>同等と判定しなかった理由で、低域の波形が一致しないことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_low_band_waveform => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_low_band_waveform", resourceCulture);
    /// <summary>同等と判定しなかった理由で、全帯域の相関が不足していることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_correlation => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_correlation", resourceCulture);
    /// <summary>同等と判定しなかった理由で、全帯域または4000Hz以下の音量比が範囲外であることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_volume => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_volume", resourceCulture);
    /// <summary>同等と判定しなかった理由で、区間ごとの音量差が大きいことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_reason_segment_volume => ResourceManager.GetString("Duplicate_merge_candidate_audio_reason_segment_volume", resourceCulture);
    /// <summary>音質の目安で、OGGが低ビットレートであることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_ogg_low_bitrate => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_ogg_low_bitrate", resourceCulture);
    /// <summary>音質の目安で、WAVが8ビットであることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_wav_8bit => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_wav_8bit", resourceCulture);
    /// <summary>音質の目安で、WAVのサンプルレートが低いことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_wav_low_rate => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_wav_low_rate", resourceCulture);
    /// <summary>音質の目安で、OGGのサンプルレートがWAVより低いことの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_ogg_lower_rate => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_ogg_lower_rate", resourceCulture);
    /// <summary>音質の目安で、WAVだけがモノラルであることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_wav_only_mono => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_wav_only_mono", resourceCulture);
    /// <summary>音質の目安で、OGGだけがモノラルであることの名前です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_ogg_only_mono => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_ogg_only_mono", resourceCulture);
    /// <summary>STATUSのツールチップで、同等と判定しなかった衝突名の理由ごとの内訳の行の書式です。{0}は項目を区切り文字でつないだ文字列です。</summary>
    public static string Duplicate_merge_candidate_audio_breakdown_format => ResourceManager.GetString("Duplicate_merge_candidate_audio_breakdown_format", resourceCulture);
    /// <summary>STATUSのツールチップで、同等と判定しなかった衝突名の音質の目安の行の書式です。{0}は項目を区切り文字でつないだ文字列です。</summary>
    public static string Duplicate_merge_candidate_audio_hint_format => ResourceManager.GetString("Duplicate_merge_candidate_audio_hint_format", resourceCulture);
    /// <summary>STATUSのツールチップの内訳と音質の目安の一項目の書式です。{0}は理由名または目安名、{1}は衝突名の数です。</summary>
    public static string Duplicate_merge_candidate_audio_count_item_format => ResourceManager.GetString("Duplicate_merge_candidate_audio_count_item_format", resourceCulture);
    /// <summary>STATUSのツールチップの内訳と音質の目安で、項目を区切る文字列です。</summary>
    public static string Duplicate_merge_candidate_audio_list_separator => ResourceManager.GetString("Duplicate_merge_candidate_audio_list_separator", resourceCulture);
    /// <summary>STATUSのツールチップで、同等と判定しなかった衝突名とその理由を並べる書式です。{0}は衝突名、{1}は理由名です。</summary>
    public static string Duplicate_merge_candidate_audio_name_reason_format => ResourceManager.GetString("Duplicate_merge_candidate_audio_name_reason_format", resourceCulture);
    /// <summary>整理候補一覧のツールバーで、選択したフォルダを確認するボタンの文言です。</summary>
    public static string Audio_duplicate_candidate_verify_selected => ResourceManager.GetString("Audio_duplicate_candidate_verify_selected", resourceCulture);
    /// <summary>整理候補一覧の右クリックメニューで、選択行のフォルダを確認する項目の文言です。</summary>
    public static string Audio_duplicate_candidate_verify_folder => ResourceManager.GetString("Audio_duplicate_candidate_verify_folder", resourceCulture);
    /// <summary>整理候補一覧のツールバーで、選択したフォルダを整理するボタンの文言です。</summary>
    public static string Audio_duplicate_organize_selected => ResourceManager.GetString("Audio_duplicate_organize_selected", resourceCulture);
    /// <summary>整理候補一覧の確認の進捗画面の見出しです。</summary>
    public static string Audio_duplicate_verify_progress_title => ResourceManager.GetString("Audio_duplicate_verify_progress_title", resourceCulture);
    /// <summary>整理候補一覧の確認の進捗画面の説明です。</summary>
    public static string Audio_duplicate_verify_progress_label => ResourceManager.GetString("Audio_duplicate_verify_progress_label", resourceCulture);
    /// <summary>整理候補一覧の確認の結果の案内の書式です。{0}は確認したフォルダ数、{1}は安全、{2}は要注意、{3}は整理不可の数です。</summary>
    public static string Audio_duplicate_verify_result_format => ResourceManager.GetString("Audio_duplicate_verify_result_format", resourceCulture);
    /// <summary>整理候補一覧の確認を取り消したときの結果の案内の書式です。{4}は着手しなかったフォルダ数です。</summary>
    public static string Audio_duplicate_verify_result_cancelled_format => ResourceManager.GetString("Audio_duplicate_verify_result_cancelled_format", resourceCulture);
    /// <summary>重複音源の探索の進捗画面の見出しです。</summary>
    public static string Audio_duplicate_search_progress_title => ResourceManager.GetString("Audio_duplicate_search_progress_title", resourceCulture);
    /// <summary>重複音源の探索の進捗画面の説明です。</summary>
    public static string Audio_duplicate_search_progress_label => ResourceManager.GetString("Audio_duplicate_search_progress_label", resourceCulture);
    /// <summary>重複音源の探索の進捗で、音源を列挙している段階の文言です。</summary>
    public static string Audio_duplicate_search_progress_enumerate => ResourceManager.GetString("Audio_duplicate_search_progress_enumerate", resourceCulture);
    /// <summary>重複音源の探索の進捗で、フォルダへ集計している段階の文言です。</summary>
    public static string Audio_duplicate_search_progress_aggregate => ResourceManager.GetString("Audio_duplicate_search_progress_aggregate", resourceCulture);
    /// <summary>整理候補一覧からの整理の進捗画面と結果の案内の見出しです。</summary>
    public static string Audio_duplicate_organize_title => ResourceManager.GetString("Audio_duplicate_organize_title", resourceCulture);
    /// <summary>整理候補一覧からの整理の進捗画面の説明です。</summary>
    public static string Audio_duplicate_organize_progress_label => ResourceManager.GetString("Audio_duplicate_organize_progress_label", resourceCulture);
    /// <summary>整理候補一覧で、未確認のフォルダが選択されたまま整理しようとしたときの案内です。</summary>
    public static string Audio_duplicate_organize_unverified_notice => ResourceManager.GetString("Audio_duplicate_organize_unverified_notice", resourceCulture);
    /// <summary>整理の確認文の1行目の書式です。{0}はフォルダ数、{1}は対象の同名のWAVとOGGの組の合計です。</summary>
    public static string Audio_duplicate_organize_confirm_pairs_format => ResourceManager.GetString("Audio_duplicate_organize_confirm_pairs_format", resourceCulture);
    /// <summary>整理の確認文で、OGGを残してWAVをごみ箱へ送ることを示す行です。</summary>
    public static string Audio_duplicate_organize_confirm_keep_ogg => ResourceManager.GetString("Audio_duplicate_organize_confirm_keep_ogg", resourceCulture);
    /// <summary>整理の確認文で、WAVを残してOGGをごみ箱へ送ることを示す行です。</summary>
    public static string Audio_duplicate_organize_confirm_keep_wav => ResourceManager.GetString("Audio_duplicate_organize_confirm_keep_wav", resourceCulture);
    /// <summary>整理の確認文で、OGGを残してWAVを完全に削除することを示す行です。</summary>
    public static string Audio_duplicate_organize_confirm_keep_ogg_permanent => ResourceManager.GetString("Audio_duplicate_organize_confirm_keep_ogg_permanent", resourceCulture);
    /// <summary>整理の確認文で、WAVを残してOGGを完全に削除することを示す行です。</summary>
    public static string Audio_duplicate_organize_confirm_keep_wav_permanent => ResourceManager.GetString("Audio_duplicate_organize_confirm_keep_wav_permanent", resourceCulture);
    /// <summary>整理の確認文の警告用の本文で、要注意のフォルダを含むことを示す行の書式です。{0}は要注意のフォルダ数です。</summary>
    public static string Audio_duplicate_organize_confirm_caution_format => ResourceManager.GetString("Audio_duplicate_organize_confirm_caution_format", resourceCulture);
    /// <summary>整理の確認文の警告用の本文で、同等と判定されていない組も一方だけが残ることを示す行の書式です。{0}は要注意のフォルダ数です。</summary>
    public static string Audio_duplicate_organize_confirm_non_equivalent_format => ResourceManager.GetString("Audio_duplicate_organize_confirm_non_equivalent_format", resourceCulture);
    /// <summary>整理の確認ダイアログで、要注意のフォルダの整理を続行する意思を示すチェックの文言です。</summary>
    public static string Audio_duplicate_organize_acknowledgment => ResourceManager.GetString("Audio_duplicate_organize_acknowledgment", resourceCulture);
    /// <summary>整理候補一覧からの整理の結果の案内の1行目の書式です。{0}は対象のフォルダ数、{1}以降は完了・一部完了・スキップ・未処理の数です。</summary>
    public static string Audio_duplicate_organize_result_format => ResourceManager.GetString("Audio_duplicate_organize_result_format", resourceCulture);
    /// <summary>整理候補一覧からの整理の結果の案内で、ごみ箱へ送った音源の合計の書式です。{0}は件数です。</summary>
    public static string Audio_duplicate_organize_result_trashed_format => ResourceManager.GetString("Audio_duplicate_organize_result_trashed_format", resourceCulture);
    /// <summary>整理候補一覧からの整理の結果の案内で、完全に削除した音源の合計の書式です。{0}は件数です。</summary>
    public static string Audio_duplicate_organize_result_deleted_format => ResourceManager.GetString("Audio_duplicate_organize_result_deleted_format", resourceCulture);
    /// <summary>整理候補一覧からの整理の結果の案内で、詳細を省略したフォルダ数の書式です。{0}は省略した数です。</summary>
    public static string Audio_duplicate_organize_result_more_format => ResourceManager.GetString("Audio_duplicate_organize_result_more_format", resourceCulture);
    /// <summary>プレイリストの未所持行の右クリックメニューで、その曲の本体フォルダと推定した所持フォルダを並べるサブメニューの見出しです。</summary>
    public static string Playlist_base_candidates => ResourceManager.GetString("Playlist_base_candidates", resourceCulture);
    /// <summary>詳細設定の「通信」節の見出しです。</summary>
    public static string Network_settings_section => ResourceManager.GetString("Network_settings_section", resourceCulture);
    /// <summary>外部難度表の同時取得数の項目名です。</summary>
    public static string Network_external_table_sync_max_concurrency_label => ResourceManager.GetString("Network_external_table_sync_max_concurrency_label", resourceCulture);
    /// <summary>外部難度表の同時取得数の説明です。</summary>
    public static string Network_external_table_sync_max_concurrency_description => ResourceManager.GetString("Network_external_table_sync_max_concurrency_description", resourceCulture);
    /// <summary>譜面・アーカイブの1ファイル上限の項目名です。</summary>
    public static string Network_url_download_max_file_size_label => ResourceManager.GetString("Network_url_download_max_file_size_label", resourceCulture);
    /// <summary>譜面・アーカイブの1ファイル上限の説明です。</summary>
    public static string Network_url_download_max_file_size_description => ResourceManager.GetString("Network_url_download_max_file_size_description", resourceCulture);
    /// <summary>配布ページの解析上限の項目名です。</summary>
    public static string Network_url_download_page_limit_label => ResourceManager.GetString("Network_url_download_page_limit_label", resourceCulture);
    /// <summary>配布ページの解析上限の説明です。</summary>
    public static string Network_url_download_page_limit_description => ResourceManager.GetString("Network_url_download_page_limit_description", resourceCulture);
    /// <summary>ファイル取得の待ち時間の項目名です。</summary>
    public static string Network_url_download_idle_timeout_label => ResourceManager.GetString("Network_url_download_idle_timeout_label", resourceCulture);
    /// <summary>ファイル取得の待ち時間の説明です。</summary>
    public static string Network_url_download_idle_timeout_description => ResourceManager.GetString("Network_url_download_idle_timeout_description", resourceCulture);
    /// <summary>外部難度表の取得期限の項目名です。</summary>
    public static string Network_external_table_request_timeout_label => ResourceManager.GetString("Network_external_table_request_timeout_label", resourceCulture);
    /// <summary>外部難度表の取得期限の説明です。</summary>
    public static string Network_external_table_request_timeout_description => ResourceManager.GetString("Network_external_table_request_timeout_description", resourceCulture);
    /// <summary>外部難度表のHTML上限の項目名です。</summary>
    public static string Network_external_table_html_limit_label => ResourceManager.GetString("Network_external_table_html_limit_label", resourceCulture);
    /// <summary>外部難度表のHTML上限の説明です。</summary>
    public static string Network_external_table_html_limit_description => ResourceManager.GetString("Network_external_table_html_limit_description", resourceCulture);
    /// <summary>外部難度表のJSON上限の項目名です。</summary>
    public static string Network_external_table_json_limit_label => ResourceManager.GetString("Network_external_table_json_limit_label", resourceCulture);
    /// <summary>外部難度表のJSON上限の説明です。</summary>
    public static string Network_external_table_json_limit_description => ResourceManager.GetString("Network_external_table_json_limit_description", resourceCulture);
    /// <summary>通信設定の入力欄に添える、表の数の単位です。</summary>
    public static string Network_unit_tables => ResourceManager.GetString("Network_unit_tables", resourceCulture);
    /// <summary>通信設定の入力欄に添える、秒の単位です。</summary>
    public static string Network_unit_seconds => ResourceManager.GetString("Network_unit_seconds", resourceCulture);
    /// <summary>通信設定の入力欄に添える、MiBの単位です。</summary>
    public static string Network_unit_mib => ResourceManager.GetString("Network_unit_mib", resourceCulture);
    /// <summary>BMS自動収集の収集元の項目名です。</summary>
    public static string Network_collection_sources_label => ResourceManager.GetString("Network_collection_sources_label", resourceCulture);
    /// <summary>収集元の選択と優先順の説明です。</summary>
    public static string Network_collection_sources_description => ResourceManager.GetString("Network_collection_sources_description", resourceCulture);
    /// <summary>本体・差分URL取り込みの並列数の項目名です。</summary>
    public static string Network_playlist_url_import_concurrency_label => ResourceManager.GetString("Network_playlist_url_import_concurrency_label", resourceCulture);
    /// <summary>本体・差分URL取り込みで使う並列数の説明です。</summary>
    public static string Network_playlist_url_import_concurrency_description => ResourceManager.GetString("Network_playlist_url_import_concurrency_description", resourceCulture);
    /// <summary>同じホストへの同時取得数の項目名です。</summary>
    public static string Network_url_download_host_concurrency_label => ResourceManager.GetString("Network_url_download_host_concurrency_label", resourceCulture);
    /// <summary>同じホストへの同時取得数の説明です。</summary>
    public static string Network_url_download_host_concurrency_description => ResourceManager.GetString("Network_url_download_host_concurrency_description", resourceCulture);
    /// <summary>BMS自動収集の並列数の項目名です。</summary>
    public static string Network_collection_concurrency_label => ResourceManager.GetString("Network_collection_concurrency_label", resourceCulture);
    /// <summary>BMS自動収集の並列数の説明です。</summary>
    public static string Network_collection_concurrency_description => ResourceManager.GetString("Network_collection_concurrency_description", resourceCulture);
    /// <summary>本体・差分URL取り込みとBMS自動収集の並列数の入力欄に添える件数の単位です。</summary>
    public static string Network_collection_concurrency_unit => ResourceManager.GetString("Network_collection_concurrency_unit", resourceCulture);
    /// <summary>サーバー負荷を理由にBMS自動収集の並列数を5以下に勧める警告です。</summary>
    public static string Network_collection_concurrency_warning => ResourceManager.GetString("Network_collection_concurrency_warning", resourceCulture);
    /// <summary>BMS SEARCH への照会間隔の項目名です。</summary>
    public static string Network_bmssearch_interval_label => ResourceManager.GetString("Network_bmssearch_interval_label", resourceCulture);
    /// <summary>BMS SEARCH への照会間隔の説明です。</summary>
    public static string Network_bmssearch_interval_description => ResourceManager.GetString("Network_bmssearch_interval_description", resourceCulture);
    /// <summary>BMS SEARCH への照会間隔の入力欄に添えるミリ秒の単位です。</summary>
    public static string Network_bmssearch_interval_unit => ResourceManager.GetString("Network_bmssearch_interval_unit", resourceCulture);
    /// <summary>サーバー負荷を理由に照会間隔を600ミリ秒以上に勧める警告です。</summary>
    public static string Network_bmssearch_interval_warning => ResourceManager.GetString("Network_bmssearch_interval_warning", resourceCulture);
    /// <summary>詳細設定の一時フォルダの節の見出しです。</summary>
    public static string TempDirectory_settings_section => ResourceManager.GetString("TempDirectory_settings_section", resourceCulture);
    /// <summary>一時フォルダの節の説明です。次回起動から適用・空欄は既定・BeMusicSeekerフォルダを作る・BMSと同じドライブにすると速いことを伝えます。</summary>
    public static string TempDirectory_settings_description => ResourceManager.GetString("TempDirectory_settings_description", resourceCulture);
    /// <summary>一時フォルダの場所の入力欄の項目名です。</summary>
    public static string TempDirectory_path_label => ResourceManager.GetString("TempDirectory_path_label", resourceCulture);
    /// <summary>一時フォルダを選ぶフォルダ選択ダイアログの見出しです。</summary>
    public static string TempDirectory_path_dialog => ResourceManager.GetString("TempDirectory_path_dialog", resourceCulture);
    /// <summary>一時フォルダが完全修飾の絶対パスでないときの拒否理由です。起動時のフォールバックの原因にも使います。</summary>
    public static string TempDirectory_error_not_absolute => ResourceManager.GetString("TempDirectory_error_not_absolute", resourceCulture);
    /// <summary>一時フォルダが存在しないときの拒否理由です。</summary>
    public static string TempDirectory_error_not_found => ResourceManager.GetString("TempDirectory_error_not_found", resourceCulture);
    /// <summary>一時フォルダに作業領域を作れないときの拒否理由です。</summary>
    public static string TempDirectory_error_not_usable => ResourceManager.GetString("TempDirectory_error_not_usable", resourceCulture);
    /// <summary>一時フォルダが登録済みのBMSフォルダの中になるときの拒否理由です。</summary>
    public static string TempDirectory_error_in_bms_root => ResourceManager.GetString("TempDirectory_error_in_bms_root", resourceCulture);
    /// <summary>現在使用中の一時フォルダの場所の表示書式です。{0}は実際に使う管理ルートです。</summary>
    public static string TempDirectory_current_location_format => ResourceManager.GetString("TempDirectory_current_location_format", resourceCulture);
    /// <summary>指定した一時フォルダを使えず既定の場所を使っているときの設定画面の警告書式です。{0}は指定フォルダー、{1}は原因です。</summary>
    public static string TempDirectory_fallback_warning => ResourceManager.GetString("TempDirectory_fallback_warning", resourceCulture);
    /// <summary>起動時に、指定した一時フォルダを使えず既定の場所を使うことを知らせる警告の書式です。{0}は指定フォルダー、{1}は実際に使う場所、{2}は原因です。</summary>
    public static string TempDirectory_startup_fallback_warning => ResourceManager.GetString("TempDirectory_startup_fallback_warning", resourceCulture);
    /// <summary>詳細設定で、一時フォルダの自動整理を切り替えるチェックボックスの名前です。</summary>
    public static string TempDirectory_auto_clean => ResourceManager.GetString("TempDirectory_auto_clean", resourceCulture);
    /// <summary>自動整理をオフにしたときに残るファイルと、オンへ戻したときに次回起動で削除されることの説明です。</summary>
    public static string TempDirectory_auto_clean_description => ResourceManager.GetString("TempDirectory_auto_clean_description", resourceCulture);
    /// <summary>保留が使っていない一時ファイルを手動で削除するボタンの名前です。</summary>
    public static string TempDirectory_cleanup_button => ResourceManager.GetString("TempDirectory_cleanup_button", resourceCulture);
    /// <summary>手動削除の確認です。完全に削除して元に戻せないことと、別のデータベースの保留も対象になることを伝えます。</summary>
    public static string TempDirectory_cleanup_confirm => ResourceManager.GetString("TempDirectory_cleanup_confirm", resourceCulture);
    /// <summary>保留一覧の復元が終わっておらず、手動削除を始められないことの案内です。</summary>
    public static string TempDirectory_cleanup_not_ready => ResourceManager.GetString("TempDirectory_cleanup_not_ready", resourceCulture);
    /// <summary>手動削除の対象がなかったことの案内です。</summary>
    public static string TempDirectory_cleanup_none => ResourceManager.GetString("TempDirectory_cleanup_none", resourceCulture);
    /// <summary>手動削除の完了の案内です。{0}は削除した作業フォルダの数です。</summary>
    public static string TempDirectory_cleanup_done_format => ResourceManager.GetString("TempDirectory_cleanup_done_format", resourceCulture);
    /// <summary>手動削除で一部を削除できなかったことの案内です。{0}は削除数、{1}は失敗数、{2}は失敗したパスと原因です。</summary>
    public static string TempDirectory_cleanup_partial_format => ResourceManager.GetString("TempDirectory_cleanup_partial_format", resourceCulture);
    /// <summary>手動削除を行えなかったことの案内です。{0}は原因です。</summary>
    public static string TempDirectory_cleanup_failed_format => ResourceManager.GetString("TempDirectory_cleanup_failed_format", resourceCulture);
    /// <summary>通信設定の整数を1増やすボタンの名前です。</summary>
    public static string Network_integer_increase => ResourceManager.GetString("Network_integer_increase", resourceCulture);
    /// <summary>通信設定の整数を1減らすボタンの名前です。</summary>
    public static string Network_integer_decrease => ResourceManager.GetString("Network_integer_decrease", resourceCulture);
    /// <summary>自動収集元「GingerRush」の表示名です。</summary>
    public static string Network_collection_source_GingerRush => ResourceManager.GetString("Network_collection_source_GingerRush", resourceCulture);
    /// <summary>自動収集元「Konmai」の表示名です。</summary>
    public static string Network_collection_source_Konmai => ResourceManager.GetString("Network_collection_source_Konmai", resourceCulture);
    /// <summary>自動収集元「URL1/URL2」の表示名です。</summary>
    public static string Network_collection_source_Urls => ResourceManager.GetString("Network_collection_source_Urls", resourceCulture);
    /// <summary>自動収集元「BMS SEARCH」の表示名です。</summary>
    public static string Network_collection_source_BmsSearch => ResourceManager.GetString("Network_collection_source_BmsSearch", resourceCulture);
    /// <summary>自動収集元「LR2IR Archive」の表示名です。</summary>
    public static string Network_collection_source_Lr2Ir => ResourceManager.GetString("Network_collection_source_Lr2Ir", resourceCulture);
    /// <summary>通信設定の入力が範囲外・整数以外のときの案内の書式です。{0}は下限、{1}は上限です。</summary>
    public static string Network_setting_range_error_format => ResourceManager.GetString("Network_setting_range_error_format", resourceCulture);
    public static string Settings_playback_custom_player => ResourceManager.GetString("Settings_playback_custom_player", resourceCulture);

    public static string Settings_playback_legacy_players => ResourceManager.GetString("Settings_playback_legacy_players", resourceCulture);

    public static string Settings_playback_legacy_players_description => ResourceManager.GetString("Settings_playback_legacy_players_description", resourceCulture);

    public static string Settings_playback_install_notice => ResourceManager.GetString("Settings_playback_install_notice", resourceCulture);

    /// <summary>内蔵プレイヤーのBMS再生タイミングを選ぶ欄の見出しです。</summary>
    public static string Settings_playback_bms_timing => ResourceManager.GetString("Settings_playback_bms_timing", resourceCulture);

    /// <summary>BMSの再生時刻を決める範囲と、譜面解釈の変更が適用される時機の案内です。</summary>
    public static string Settings_playback_bms_timing_description => ResourceManager.GetString("Settings_playback_bms_timing_description", resourceCulture);

    /// <summary>演奏と速度線に用いる描画方式の見出しです。</summary>
    public static string Playback_viewer_draw_style => ResourceManager.GetString("Playback_viewer_draw_style", resourceCulture);

    /// <summary>描画方式の選択欄の説明です。再生パネルと共通の設定であることと、切替が再生時刻や音声に及ばないことを示します。</summary>
    public static string Settings_playback_draw_style_description => ResourceManager.GetString("Settings_playback_draw_style_description", resourceCulture);

    /// <summary>OpenLR2方式に合わせる描画方式の選択肢です。</summary>
    public static string Playback_viewer_draw_style_open_lr2 => ResourceManager.GetString("Playback_viewer_draw_style_open_lr2", resourceCulture);

    /// <summary>BMZ Player方式に合わせる描画方式の選択肢です。</summary>
    public static string Playback_viewer_draw_style_bmz => ResourceManager.GetString("Playback_viewer_draw_style_bmz", resourceCulture);

    /// <summary>スキンで設定するレーンカバーの割合の見出しです。</summary>
    public static string Playback_viewer_cover_skin => ResourceManager.GetString("Playback_viewer_cover_skin", resourceCulture);
    public static string Playback_viewer_cover_gray => ResourceManager.GetString("Playback_viewer_cover_gray", resourceCulture);
    public static string Playback_viewer_cover_black => ResourceManager.GetString("Playback_viewer_cover_black", resourceCulture);
    public static string Playback_viewer_cover => ResourceManager.GetString("Playback_viewer_cover", resourceCulture);

    /// <summary>既定のBMS再生タイミングの選択肢です。</summary>
    public static string Settings_playback_bms_timing_standard => ResourceManager.GetString("Settings_playback_bms_timing_standard", resourceCulture);

    /// <summary>LR2風のBMS再生タイミングの選択肢です。</summary>
    public static string Settings_playback_bms_timing_lr2 => ResourceManager.GetString("Settings_playback_bms_timing_lr2", resourceCulture);

    /// <summary>LR2互換の再生時刻を確定できないときに表示します。{0}は確定できなかった値の説明です。</summary>
    public static string Lr2PlaybackTimingUnsupportedValue => ResourceManager.GetString("Lr2PlaybackTimingUnsupportedValue", resourceCulture);

    public static string Settings_playback_arguments => ResourceManager.GetString("Settings_playback_arguments", resourceCulture);

    public static string Settings_playback_executable_invalid => ResourceManager.GetString("Settings_playback_executable_invalid", resourceCulture);

    public static string Playback_external_requires_internal => ResourceManager.GetString("Playback_external_requires_internal", resourceCulture);

    public static string Tooltip_play_external => ResourceManager.GetString("Tooltip_play_external", resourceCulture);

    public static string Tooltip_mbmplay_previous => ResourceManager.GetString("Tooltip_mbmplay_previous", resourceCulture);

    /// <summary>mBMplayでbmsonも再生する選択肢の表示名です。</summary>
    public static string Settings_playback_mbmplay_bmson => ResourceManager.GetString("Settings_playback_mbmplay_bmson", resourceCulture);

    public static string Settings_playback_mbmplay_description => ResourceManager.GetString("Settings_playback_mbmplay_description", resourceCulture);

    public static string Settings_playback_custom_description => ResourceManager.GetString("Settings_playback_custom_description", resourceCulture);

    /// <summary>譜面ビューアの表示リソースを取得します。</summary>
    public static string Playback_viewer_title => ResourceManager.GetString("Playback_viewer_title", resourceCulture);

    /// <summary>スキン設定の見出しを取得します。</summary>
    public static string Playback_viewer_skin => ResourceManager.GetString("Playback_viewer_skin", resourceCulture);

    /// <summary>演奏オプションの節見出しです。</summary>
    public static string Playback_viewer_play_options => ResourceManager.GetString("Playback_viewer_play_options", resourceCulture);

    /// <summary>「POP（アニメON）」の表示リソースを取得します。</summary>
    public static string Playback_viewer_pop => ResourceManager.GetString("Playback_viewer_pop", resourceCulture);

    /// <summary>「POP（アニメOFF）」の表示リソースを取得します。</summary>
    public static string Playback_viewer_pop_static => ResourceManager.GetString("Playback_viewer_pop_static", resourceCulture);

    /// <summary>「PMS-beat」の表示リソースを取得します。</summary>
    public static string Playback_viewer_pms_beat => ResourceManager.GetString("Playback_viewer_pms_beat", resourceCulture);

    /// <summary>「PMS-beat（拍拡大）」の表示リソースを取得します。</summary>
    public static string Playback_viewer_pms_beat_pulse => ResourceManager.GetString("Playback_viewer_pms_beat_pulse", resourceCulture);

    /// <summary>「リフト (DIP)」の表示リソースを取得します。</summary>
    public static string Playback_viewer_lift => ResourceManager.GetString("Playback_viewer_lift", resourceCulture);

    /// <summary>「小節線の濃さ (%)」の表示リソースを取得します。</summary>
    public static string Playback_viewer_measure_opacity => ResourceManager.GetString("Playback_viewer_measure_opacity", resourceCulture);

    /// <summary>「判定線の点滅」の表示リソースを取得します。</summary>
    public static string Playback_viewer_flash_line => ResourceManager.GetString("Playback_viewer_flash_line", resourceCulture);

    /// <summary>「下段幅」の表示リソースを取得します。</summary>
    public static string Playback_viewer_lower_width => ResourceManager.GetString("Playback_viewer_lower_width", resourceCulture);

    /// <summary>「上段幅」の表示リソースを取得します。</summary>
    public static string Playback_viewer_upper_width => ResourceManager.GetString("Playback_viewer_upper_width", resourceCulture);

    /// <summary>「ノーツ表示時間(DIP/秒)」の表示リソースを取得します。</summary>
    public static string Playback_viewer_time_travel => ResourceManager.GetString("Playback_viewer_time_travel", resourceCulture);

    /// <summary>「ノーツ表示時間(DIP/拍)」の表示リソースを取得します。</summary>
    public static string Playback_viewer_beat_travel => ResourceManager.GetString("Playback_viewer_beat_travel", resourceCulture);

    /// <summary>「実時間1秒あたりの表示距離です。」の表示リソースを取得します。</summary>
    public static string Playback_viewer_time_hint => ResourceManager.GetString("Playback_viewer_time_hint", resourceCulture);

    /// <summary>「四分音符1拍あたりの表示距離です。」の表示リソースを取得します。</summary>
    public static string Playback_viewer_beat_hint => ResourceManager.GetString("Playback_viewer_beat_hint", resourceCulture);

    /// <summary>「選択スキンを既定に戻す」の表示リソースを取得します。</summary>
    public static string Playback_viewer_reset => ResourceManager.GetString("Playback_viewer_reset", resourceCulture);

    /// <summary>ノーツの外観選択の表示名を取得します。</summary>
    public static string Playback_viewer_note_skin => ResourceManager.GetString("Playback_viewer_note_skin", resourceCulture);

    /// <summary>通常ボムの外観選択の表示名を取得します。</summary>
    public static string Playback_viewer_hit_explosion_skin => ResourceManager.GetString("Playback_viewer_hit_explosion_skin", resourceCulture);

    /// <summary>保持中のLNのボムの外観選択の表示名を取得します。</summary>
    public static string Playback_viewer_held_long_explosion_skin => ResourceManager.GetString("Playback_viewer_held_long_explosion_skin", resourceCulture);

    /// <summary>単色ノーツの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_simple => ResourceManager.GetString("Playback_viewer_skin_simple", resourceCulture);

    /// <summary>Originalの演出の選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_standard => ResourceManager.GetString("Playback_viewer_skin_standard", resourceCulture);

    /// <summary>保持ボムなしの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_none => ResourceManager.GetString("Playback_viewer_skin_none", resourceCulture);

    /// <summary>Defaultの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_default => ResourceManager.GetString("Playback_viewer_skin_default", resourceCulture);

    /// <summary>Pastelの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_pastel => ResourceManager.GetString("Playback_viewer_skin_pastel", resourceCulture);

    /// <summary>Lightの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_light => ResourceManager.GetString("Playback_viewer_skin_light", resourceCulture);

    /// <summary>PMSの単色の表示名を取得します。</summary>
    public static string Playback_viewer_pms_skin_simple => ResourceManager.GetString("Playback_viewer_pms_skin_simple", resourceCulture);

    /// <summary>PMSで使うbeat系Defaultの表示名を取得します。</summary>
    public static string Playback_viewer_pms_skin_beat_default => ResourceManager.GetString("Playback_viewer_pms_skin_beat_default", resourceCulture);

    /// <summary>PMSで使うbeat系Simpleの表示名を取得します。</summary>
    public static string Playback_viewer_pms_skin_beat_simple => ResourceManager.GetString("Playback_viewer_pms_skin_beat_simple", resourceCulture);

    /// <summary>PMSで使うbeat系Pastelの表示名を取得します。</summary>
    public static string Playback_viewer_pms_skin_beat_pastel => ResourceManager.GetString("Playback_viewer_pms_skin_beat_pastel", resourceCulture);

    /// <summary>PMSで使うbeat系Lightの表示名を取得します。</summary>
    public static string Playback_viewer_pms_skin_beat_light => ResourceManager.GetString("Playback_viewer_pms_skin_beat_light", resourceCulture);

    /// <summary>ninthの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_ninth => ResourceManager.GetString("Playback_viewer_skin_ninth", resourceCulture);

    /// <summary>Smog-Starの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_smog_star => ResourceManager.GetString("Playback_viewer_skin_smog_star", resourceCulture);

    /// <summary>Default (Not glow)の選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_default_static => ResourceManager.GetString("Playback_viewer_skin_default_static", resourceCulture);

    /// <summary>Tricolorの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_tricolor => ResourceManager.GetString("Playback_viewer_skin_tricolor", resourceCulture);

    /// <summary>Tricolor (Not glow)の選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_skin_tricolor_static => ResourceManager.GetString("Playback_viewer_skin_tricolor_static", resourceCulture);

    /// <summary>画面左側の鍵配置を再抽選するボタンの表示名を取得します。</summary>
    public static string Playback_viewer_reroll_left => ResourceManager.GetString("Playback_viewer_reroll_left", resourceCulture);

    /// <summary>画面右側の鍵配置を再抽選するボタンの表示名を取得します。</summary>
    public static string Playback_viewer_reroll_right => ResourceManager.GetString("Playback_viewer_reroll_right", resourceCulture);

    /// <summary>SPLITで黒鍵の並びを選ぶ欄の名前です。</summary>
    public static string Playback_viewer_split_black => ResourceManager.GetString("Playback_viewer_split_black", resourceCulture);

    /// <summary>SPLITで白鍵の並びを選ぶ欄の名前です。</summary>
    public static string Playback_viewer_split_white => ResourceManager.GetString("Playback_viewer_split_white", resourceCulture);

    /// <summary>譜面ビューアの表示方式を選ぶ欄の見出しを取得します。</summary>
    public static string Playback_viewer_mode => ResourceManager.GetString("Playback_viewer_mode", resourceCulture);

    /// <summary>表示方式の演奏表示の選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_game => ResourceManager.GetString("Playback_viewer_game", resourceCulture);

    /// <summary>時間軸の表示リソースを取得します。</summary>
    public static string Playback_viewer_time => ResourceManager.GetString("Playback_viewer_time", resourceCulture);

    /// <summary>拍軸の表示リソースを取得します。</summary>
    public static string Playback_viewer_beat => ResourceManager.GetString("Playback_viewer_beat", resourceCulture);

    /// <summary>白鍵とPMS鍵のレーン幅（DIP）を入力する欄のラベルを取得します。</summary>
    public static string Playback_viewer_key_width => ResourceManager.GetString("Playback_viewer_key_width", resourceCulture);

    /// <summary>黒鍵のレーン幅（DIP）を入力する欄のラベルを取得します。</summary>
    public static string Playback_viewer_black_key_width => ResourceManager.GetString("Playback_viewer_black_key_width", resourceCulture);

    /// <summary>演奏表示の速度の基準となるBPMを選ぶ欄のラベルを取得します。</summary>
    public static string Playback_viewer_reference_bpm => ResourceManager.GetString("Playback_viewer_reference_bpm", resourceCulture);

    /// <summary>演奏表示の基準に主BPMを使う選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_bpm_main => ResourceManager.GetString("Playback_viewer_bpm_main", resourceCulture);

    /// <summary>演奏表示の基準に開始時のBPMを使う選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_bpm_start => ResourceManager.GetString("Playback_viewer_bpm_start", resourceCulture);

    /// <summary>演奏表示の基準に最大BPMを使う選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_bpm_max => ResourceManager.GetString("Playback_viewer_bpm_max", resourceCulture);

    /// <summary>演奏表示の基準に最小BPMを使う選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_bpm_min => ResourceManager.GetString("Playback_viewer_bpm_min", resourceCulture);

    /// <summary>演奏表示の基準に譜面のBPMを使わず固定のBPM 150を使う選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_bpm_off => ResourceManager.GetString("Playback_viewer_bpm_off", resourceCulture);

    /// <summary>SPとDP左側の鍵配置を選ぶ欄のラベルを取得します。</summary>
    public static string Playback_viewer_left_arrangement => ResourceManager.GetString("Playback_viewer_left_arrangement", resourceCulture);

    /// <summary>DP右側の鍵配置を選ぶ欄のラベルを取得します。</summary>
    public static string Playback_viewer_right_arrangement => ResourceManager.GetString("Playback_viewer_right_arrangement", resourceCulture);

    /// <summary>正規の鍵配置を使う選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_arrangement_normal => ResourceManager.GetString("Playback_viewer_arrangement_normal", resourceCulture);

    /// <summary>鍵の並びを左右反転する選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_arrangement_mirror => ResourceManager.GetString("Playback_viewer_arrangement_mirror", resourceCulture);

    /// <summary>鍵の並びをランダムに入れ替える選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_arrangement_random => ResourceManager.GetString("Playback_viewer_arrangement_random", resourceCulture);

    /// <summary>鍵の並びを循環させるR-RANDOMの選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_arrangement_rotational => ResourceManager.GetString("Playback_viewer_arrangement_rotational", resourceCulture);

    /// <summary>元の鍵番号で配置を指定する選択肢の表示名を取得します。</summary>
    public static string Playback_viewer_arrangement_numeric => ResourceManager.GetString("Playback_viewer_arrangement_numeric", resourceCulture);

    /// <summary>配置先の左から順に元の鍵番号を入力するための案内文を取得します。</summary>
    public static string Playback_viewer_key_sequence => ResourceManager.GetString("Playback_viewer_key_sequence", resourceCulture);

    /// <summary>数値指定の鍵の並びをドラッグまたはキー操作で並べ替える方法の案内文を取得します。</summary>
    public static string Playback_viewer_key_order => ResourceManager.GetString("Playback_viewer_key_order", resourceCulture);

    /// <summary>SPの皿・ホイールを置くプレイサイドを選ぶ欄の見出しです。</summary>
    public static string Playback_viewer_playside => ResourceManager.GetString("Playback_viewer_playside", resourceCulture);

    /// <summary>DPの左右の元パートを交換する設定の表示名を取得します。</summary>
    public static string Playback_viewer_double_flip => ResourceManager.GetString("Playback_viewer_double_flip", resourceCulture);

    /// <summary>LN保持を強調する設定の表示名を取得します。</summary>
    public static string Playback_viewer_held_long => ResourceManager.GetString("Playback_viewer_held_long", resourceCulture);

    /// <summary>判定時のボムを表示する設定の表示名を取得します。</summary>
    public static string Playback_viewer_hit_explosion => ResourceManager.GetString("Playback_viewer_hit_explosion", resourceCulture);

    /// <summary>押されたレーンにキービームを表示する設定の表示名を取得します。</summary>
    public static string Playback_viewer_key_beam => ResourceManager.GetString("Playback_viewer_key_beam", resourceCulture);

    /// <summary>9KEYSで長押しにもキービームを出す設定の表示名です。</summary>
    public static string Playback_viewer_long_key_beam => ResourceManager.GetString("Playback_viewer_long_key_beam", resourceCulture);

    /// <summary>DPの両面の間隔を入力する欄の表示名を取得します。</summary>
    public static string Playback_viewer_double_gap => ResourceManager.GetString("Playback_viewer_double_gap", resourceCulture);

    /// <summary>ボムの最大径の表示名と入力範囲を取得します。</summary>
    public static string Playback_viewer_bomb_diameter => ResourceManager.GetString("Playback_viewer_bomb_diameter", resourceCulture);

    /// <summary>キービームの長さの表示名と入力範囲を取得します。</summary>
    public static string Playback_viewer_key_beam_length => ResourceManager.GetString("Playback_viewer_key_beam_length", resourceCulture);

    /// <summary>判定の上下補正の表示名・単位・範囲・正方向を取得します。</summary>
    public static string Playback_viewer_judgment_offset_y => ResourceManager.GetString("Playback_viewer_judgment_offset_y", resourceCulture);

    /// <summary>判定の倍率の表示名と入力範囲を取得します。</summary>
    public static string Playback_viewer_judgment_scale => ResourceManager.GetString("Playback_viewer_judgment_scale", resourceCulture);

    /// <summary>拍に合わせて発光するグローの設定名を取得します。</summary>
    public static string Playback_viewer_hit_glow => ResourceManager.GetString("Playback_viewer_hit_glow", resourceCulture);

    /// <summary>判定文字とコンボを表示する設定名を取得します。</summary>
    public static string Playback_viewer_judgment_text => ResourceManager.GetString("Playback_viewer_judgment_text", resourceCulture);

    /// <summary>beatとkeyboardに表示するGREATを取得します。</summary>
    public static string Playback_viewer_great => ResourceManager.GetString("Playback_viewer_great", resourceCulture);

    /// <summary>PMSに表示するCOOL!!を取得します。</summary>
    public static string Playback_viewer_cool => ResourceManager.GetString("Playback_viewer_cool", resourceCulture);

    /// <summary>皿幅の表示リソースを取得します。</summary>
    public static string Playback_viewer_scratch_width => ResourceManager.GetString("Playback_viewer_scratch_width", resourceCulture);

    /// <summary>ノーツ幅の表示リソースを取得します。</summary>
    public static string Playback_viewer_note_width => ResourceManager.GetString("Playback_viewer_note_width", resourceCulture);

    /// <summary>ノーツ厚さの表示リソースを取得します。</summary>
    public static string Playback_viewer_note_thickness => ResourceManager.GetString("Playback_viewer_note_thickness", resourceCulture);

    /// <summary>境界線の表示リソースを取得します。</summary>
    public static string Playback_viewer_lane_line => ResourceManager.GetString("Playback_viewer_lane_line", resourceCulture);

    /// <summary>レーン背景の色強度の表示名を取得します。</summary>
    public static string Playback_viewer_lane_background_intensity => ResourceManager.GetString("Playback_viewer_lane_background_intensity", resourceCulture);

    /// <summary>レーン境界線の色強度の表示名を取得します。</summary>
    public static string Playback_viewer_lane_line_intensity => ResourceManager.GetString("Playback_viewer_lane_line_intensity", resourceCulture);

    /// <summary>小節線の表示リソースを取得します。</summary>
    public static string Playback_viewer_measure_line => ResourceManager.GetString("Playback_viewer_measure_line", resourceCulture);

    /// <summary>イベント線の表示リソースを取得します。</summary>
    public static string Playback_viewer_event_line => ResourceManager.GetString("Playback_viewer_event_line", resourceCulture);

    /// <summary>判定線の表示リソースを取得します。</summary>
    public static string Playback_viewer_judgment_line => ResourceManager.GetString("Playback_viewer_judgment_line", resourceCulture);

    /// <summary>レーン高の表示リソースを取得します。</summary>
    public static string Playback_viewer_view_height => ResourceManager.GetString("Playback_viewer_view_height", resourceCulture);

    /// <summary>演奏表示で基準BPM・SCROLL倍率1のときに上端から判定線まで進む時間（ms）を入力する欄のラベルを取得します。</summary>
    public static string Playback_viewer_game_travel => ResourceManager.GetString("Playback_viewer_game_travel", resourceCulture);

    /// <summary>ノーツ表示時間と換算する緑数字の入力欄の名前です。</summary>
    public static string Playback_viewer_green_number => ResourceManager.GetString("Playback_viewer_green_number", resourceCulture);

    /// <summary>小節番号の表示リソースを取得します。</summary>
    public static string Playback_viewer_measure_numbers => ResourceManager.GetString("Playback_viewer_measure_numbers", resourceCulture);

    /// <summary>BPM変化の表示リソースを取得します。</summary>
    public static string Playback_viewer_bpm => ResourceManager.GetString("Playback_viewer_bpm", resourceCulture);

    /// <summary>SCROLL変化の表示リソースを取得します。</summary>
    public static string Playback_viewer_scroll => ResourceManager.GetString("Playback_viewer_scroll", resourceCulture);

    /// <summary>STOPの表示リソースを取得します。</summary>
    public static string Playback_viewer_stop => ResourceManager.GetString("Playback_viewer_stop", resourceCulture);

    /// <summary>不可視ノーツの表示リソースを取得します。</summary>
    public static string Playback_viewer_invisible => ResourceManager.GetString("Playback_viewer_invisible", resourceCulture);

    /// <summary>BGAを表示するかを切り替える設定項目の文言を取得します。</summary>
    public static string PlaybackViewerShowBga => ResourceManager.GetString("PlaybackViewerShowBga", resourceCulture);

    /// <summary>シークバーの表示リソースを取得します。</summary>
    public static string Playback_viewer_seek => ResourceManager.GetString("Playback_viewer_seek", resourceCulture);

    /// <summary>標準の表示リソースを取得します。</summary>
    public static string Playback_viewer_standard => ResourceManager.GetString("Playback_viewer_standard", resourceCulture);

    /// <summary>ノーツ密度付きの表示リソースを取得します。</summary>
    public static string Playback_viewer_density => ResourceManager.GetString("Playback_viewer_density", resourceCulture);

    /// <summary>この譜面のレーン配置は表示に対応していません。の表示リソースを取得します。</summary>
    public static string Playback_viewer_unsupported => ResourceManager.GetString("Playback_viewer_unsupported", resourceCulture);

    /// <summary>譜面を表示できませんでした。の表示リソースを取得します。</summary>
    public static string Playback_viewer_failed => ResourceManager.GetString("Playback_viewer_failed", resourceCulture);

    /// <summary>ノーツ密度を表示できませんでした。の表示リソースを取得します。</summary>
    public static string Playback_viewer_density_failed => ResourceManager.GetString("Playback_viewer_density_failed", resourceCulture);
    /// <summary>速度線の設定に使用する文言です。</summary>
    public static string Playback_viewer_speed_lines => ResourceManager.GetString("Playback_viewer_speed_lines", resourceCulture);

    /// <summary>縦横比の設定に使用する文言です。</summary>
    public static string Playback_viewer_bga_ratio => ResourceManager.GetString("Playback_viewer_bga_ratio", resourceCulture);

    /// <summary>正方形の設定に使用する文言です。</summary>
    public static string Playback_viewer_bga_square => ResourceManager.GetString("Playback_viewer_bga_square", resourceCulture);

    /// <summary>BGAの位置を選ぶ欄の見出しです。</summary>
    public static string Playback_viewer_bga_position => ResourceManager.GetString("Playback_viewer_bga_position", resourceCulture);

    /// <summary>BGAを譜面の右に置く選択肢です。</summary>
    public static string Playback_viewer_position_right => ResourceManager.GetString("Playback_viewer_position_right", resourceCulture);

    /// <summary>BGAを譜面の左に置く選択肢です。</summary>
    public static string Playback_viewer_position_left => ResourceManager.GetString("Playback_viewer_position_left", resourceCulture);

    /// <summary>外側背景の透明度(%)の設定に使用する文言です。</summary>
    public static string Playback_viewer_outer_transparency => ResourceManager.GetString("Playback_viewer_outer_transparency", resourceCulture);

}
