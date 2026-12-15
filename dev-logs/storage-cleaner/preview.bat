@echo off
python -I -S -B "%~dp0preview.py" %*
exit /b %errorlevel%
