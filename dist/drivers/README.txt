Place vendor-supplied WHCP-signed USB Audio Class 2.0 driver packages here
(each driver in its own subfolder containing .inf, .cat, and .sys files)
before running build-setup.ps1 or dist\install.cmd.

Example layout:
  dist\drivers\savitech-whcp\
    BvoHdUAC.inf
    BvoHdA64.cat
    amd64\BvoHdUAC.sys

Third-party proprietary driver binaries are not redistributed in this repository.
