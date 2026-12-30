mod launch_options;
mod parse;

#[cfg(test)]
mod tests;

pub use launch_options::clear_launch_options_for_steam;
#[cfg(target_os = "macos")]
pub(crate) use launch_options::inspect_launch_options_for_steam;
pub(crate) use launch_options::SteamLaunchOptionsState;
pub(crate) use parse::{parse_library_folders, THE_BAZAAR_APP_ID};
