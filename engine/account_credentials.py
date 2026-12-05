"""OS credential vault for the Vidi Account session."""
import os
import sys


def vault():
    if sys.platform == 'darwin':
        from keyring.backends.macOS import Keyring
    elif os.name == 'nt':
        from keyring.backends.Windows import WinVaultKeyring as Keyring
    else:
        raise ValueError('Vidi Account requires the desktop credential store.')
    store = Keyring()
    if os.name == 'nt':
        store.persist = 'local machine'
    return store
