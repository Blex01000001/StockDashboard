@echo off
rem Pull the latest program code from GitHub (master) before starting. Never stops the caller: every problem only prints a warning.
rem Safe rules: only when git exists, this folder is a git clone, branch is master, no uncommitted changes, and fast-forward is possible.
rem appsettings.json and *.db are git-ignored, so your settings and database are never touched.
rem Whole body is one block so cmd parses it before git replaces this file.
setlocal enabledelayedexpansion
chcp 65001 >nul
cd /d "%~dp0.."
(
  where git >nul 2>nul
  if errorlevel 1 (
    echo [update-app] git not found - skip update. Install Git for Windows to enable auto update.
    exit /b 0
  )
  git rev-parse --is-inside-work-tree >nul 2>nul
  if errorlevel 1 (
    echo [update-app] This folder is not a git clone - skip update.
    exit /b 0
  )
  for /f "delims=" %%b in ('git rev-parse --abbrev-ref HEAD') do set BR=%%b
  if /i not "!BR!"=="master" (
    echo [update-app] Current branch is "!BR!", not master - skip update.
    exit /b 0
  )
  set DIRTY=
  for /f "delims=" %%s in ('git status --porcelain --untracked-files=no') do set DIRTY=1
  if defined DIRTY (
    echo [update-app] You have uncommitted changes - skip update to keep them. Commit or discard them to update.
    exit /b 0
  )
  for /f "delims=" %%h in ('git rev-parse --short HEAD') do set OLDH=%%h
  git fetch origin master
  if errorlevel 1 (
    echo [update-app] Cannot reach GitHub - skip update, start with current version !OLDH!.
    exit /b 0
  )
  git merge --ff-only origin/master >nul 2>nul
  if errorlevel 1 (
    echo [update-app] Cannot fast-forward to origin/master - skip update, start with current version !OLDH!.
    exit /b 0
  )
  for /f "delims=" %%h in ('git rev-parse --short HEAD') do set NEWH=%%h
  if "!OLDH!"=="!NEWH!" (
    echo [update-app] Already up to date: !NEWH!
  ) else (
    echo [update-app] Updated !OLDH! to !NEWH!. Changes:
    git --no-pager log --oneline !OLDH!..!NEWH!
    git --no-pager diff --quiet !OLDH! !NEWH! -- appsettings.Example.json
    if errorlevel 1 echo [update-app] NOTE: appsettings.Example.json changed - compare it with your appsettings.json for new keys.
  )
  exit /b 0
)
